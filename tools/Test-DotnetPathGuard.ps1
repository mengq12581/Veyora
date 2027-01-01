#Requires -Version 7
<#
  防回归静态检查：
  1. 仓内所有直接或常见间接调用 dotnet 的脚本入口（.ps1/.psm1/.cmd/.bat），必须在首次调用之前
     顶层显式设置 $env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = 'false'（.cmd 支持 set "...=false" 后接 && 等合法写法），
     覆盖旧父进程可能继承的环境，避免 dotnet CLI 自动把全局工具目录追加进用户 PATH。
  2. 禁止脚本持久写 PATH（[Environment]::SetEnvironmentVariable(..., 'User'|'Machine')、setx PATH、
     reg add/delete ... Environment ... Path、注册表 provider 写 HKCU/HKLM Environment\Path 等）；
     合法的进程级设置（$env:Path 赋值、SetEnvironmentVariable(..., 'Process') 或缺省范围、只读查询）不误报。
  3. 内置静态负例/正例自检（内存解析，不落盘、不调用 dotnet、不改环境变量与注册表）。
  本脚本只做静态分析（PowerShell AST 与文本），不调用 dotnet，不改环境变量与注册表。
  用法：pwsh -NoProfile -File tools\Test-DotnetPathGuard.ps1
  可选：-RepoRoot <仓库根>（默认取本脚本父目录）
#>
param(
    [string]$RepoRoot
)

$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)

$script:SwitchParameters = @(
    'wait', 'passthru', 'nonewwindow', 'usenewenvironment', 'loaduserprofile',
    'force', 'recurse', 'whatif', 'confirm', 'verbose', 'debug'
)

$script:RegistryPathWriterCommands = @{
    'set-itemproperty' = 'property'
    'new-itemproperty' = 'property'
    'remove-itemproperty' = 'property'
    'clear-itemproperty' = 'property'
    'rename-itemproperty' = 'property'
    'set-item' = 'item'
    'new-item' = 'item'
    'remove-item' = 'item'
    'clear-item' = 'item'
    'rename-item' = 'item'
    'move-item' = 'item'
}

function Get-LiteralText {
    param($Node)
    if ($null -eq $Node) {
        return $null
    }

    $expression = $Node
    if ($expression -is [System.Management.Automation.Language.CommandExpressionAst]) {
        $expression = $expression.Expression
    }

    if ($expression -is [System.Management.Automation.Language.StringConstantExpressionAst]) {
        return [string]$expression.Value
    }

    if ($expression -is [System.Management.Automation.Language.ConstantExpressionAst]) {
        return [string]$expression.Value
    }

    if ($expression -is [System.Management.Automation.Language.ExpandableStringExpressionAst] -and $expression.NestedExpressions.Count -eq 0) {
        return [string]$expression.Value
    }

    return $null
}

function Get-ExecutableLeafName {
    param([string]$Name)
    if ([string]::IsNullOrWhiteSpace($Name)) {
        return ''
    }

    $trimmed = $Name.Trim().Trim("'", '"')
    $normalized = $trimmed -replace '/', '\'
    return [System.IO.Path]::GetFileName($normalized)
}

function Test-IsDotnetCommandName {
    param([string]$Name)
    if ([string]::IsNullOrWhiteSpace($Name)) {
        return $false
    }

    $trimmed = $Name.Trim().Trim("'", '"')
    return ($trimmed -match '^(?:.*[\\/])?dotnet(?:\.exe)?$')
}

function Get-CommandCallInfo {
    param($Command)
    $elements = @($Command.CommandElements)
    $name = $Command.GetCommandName()
    $named = @{}
    $positional = New-Object System.Collections.Generic.List[object]
    for ($i = 1; $i -lt $elements.Count; $i++) {
        $element = $elements[$i]
        if ($element -is [System.Management.Automation.Language.CommandParameterAst]) {
            $parameterName = $element.ParameterName.ToLowerInvariant()
            if ($null -ne $element.Argument) {
                $named[$parameterName] = $element.Argument
            } elseif ($script:SwitchParameters -contains $parameterName) {
                $named[$parameterName] = $true
            } elseif ($i + 1 -lt $elements.Count -and $elements[$i + 1] -isnot [System.Management.Automation.Language.CommandParameterAst]) {
                $named[$parameterName] = $elements[$i + 1]
                $i++
            } else {
                $named[$parameterName] = $true
            }
        } else {
            $positional.Add($element)
        }
    }

    return [pscustomobject]@{
        Name = $name
        Named = $named
        Positional = @($positional.ToArray())
        Elements = $elements
    }
}

function Get-LatestAssignment {
    param($Context, [string]$Name, [int]$Line)
    $found = $null
    foreach ($assignment in $Context.Assignments) {
        if ($assignment.Name -ne $Name) {
            continue
        }

        if ($assignment.Line -gt $Line) {
            continue
        }

        if ($null -eq $found -or $assignment.Line -ge $found.Line) {
            $found = $assignment
        }
    }

    return $found
}

function Resolve-NodeText {
    param($Node, $Context, [int]$Line, [int]$Depth = 0)
    if ($null -eq $Node -or $Depth -gt 8) {
        return $null
    }

    $literal = Get-LiteralText $Node
    if ($null -ne $literal) {
        return $literal
    }

    if ($Node -is [System.Management.Automation.Language.VariableExpressionAst]) {
        if ($null -eq $Context) {
            return $null
        }

        $name = $Node.VariablePath.UserPath.ToLowerInvariant()
        $assignment = Get-LatestAssignment $Context $name $Line
        $guard = 0
        while ($null -ne $assignment -and $assignment.Kind -eq 'variable' -and $guard -lt 8) {
            $assignment = Get-LatestAssignment $Context $assignment.SourceVariable $assignment.Line
            $guard++
        }

        if ($null -eq $assignment) {
            return $null
        }

        if ($assignment.Kind -eq 'literal') {
            return $assignment.Literal
        }

        return $null
    }

    if ($Node -is [System.Management.Automation.Language.MemberExpressionAst]) {
        return [string]$Node.Extent.Text
    }

    return $null
}

function Test-AstContainsGetCommandDotnetRaw {
    param($Node, $Context = $null, [int]$Line = 0, [int]$Depth = 0)
    if ($null -eq $Node -or $Depth -gt 8) {
        return $false
    }

    $commands = New-Object System.Collections.Generic.List[object]
    if ($Node -is [System.Management.Automation.Language.CommandAst]) {
        $commands.Add($Node)
    }

    foreach ($nested in $Node.FindAll({ param($item) $item -is [System.Management.Automation.Language.CommandAst] }, $true)) {
        $commands.Add($nested)
    }

    foreach ($command in $commands) {
        $commandName = [string]$command.GetCommandName()
        if ($commandName -notmatch '^(Get-Command|gcm)$') {
            continue
        }

        $info = Get-CommandCallInfo $command
        $target = $null
        if ($info.Named.ContainsKey('name')) {
            $target = $info.Named['name']
        } elseif ($info.Positional.Count -gt 0) {
            $target = $info.Positional[0]
        }

        if ($null -eq $target) {
            continue
        }

        $literal = Get-LiteralText $target
        if ($null -ne $literal -and (Test-IsDotnetCommandName $literal)) {
            return $true
        }

        if ($null -ne $Context) {
            $resolved = Resolve-NodeText $target $Context $Line ($Depth + 1)
            if ($null -ne $resolved -and (Test-IsDotnetCommandName $resolved)) {
                return $true
            }
        }
    }

    return $false
}

function Test-IsRegistryEnvironmentProviderPath {
    param([string]$Path)
    if ([string]::IsNullOrWhiteSpace($Path)) {
        return $false
    }

    $normalized = ($Path.Trim().Trim("'", '"') -replace '/', '\').TrimEnd('\')
    if ($normalized -imatch '^(?:HKCU:|Registry::HKEY_CURRENT_USER|HKEY_CURRENT_USER)\\Environment(?:\\Path)?$') {
        return $true
    }

    if ($normalized -imatch '^(?:HKLM:|Registry::HKEY_LOCAL_MACHINE|HKEY_LOCAL_MACHINE)\\SYSTEM\\CurrentControlSet\\Control\\Session Manager\\Environment(?:\\Path)?$') {
        return $true
    }

    return $false
}

function Test-IsRegistryEnvironmentValuePath {
    param([string]$Path)
    if ([string]::IsNullOrWhiteSpace($Path)) {
        return $false
    }

    $normalized = ($Path.Trim().Trim("'", '"') -replace '/', '\').TrimEnd('\')
    return ($normalized -imatch '\\Path$' -and (Test-IsRegistryEnvironmentProviderPath $normalized))
}

function Test-IsRegistryEnvironmentSubKeyArgument {
    param([string]$Text)
    if ([string]::IsNullOrWhiteSpace($Text)) {
        return $false
    }

    $normalized = ($Text.Trim().Trim("'", '"') -replace '/', '\').TrimEnd('\')
    if ($normalized -imatch '^(?:Environment|Path)$') {
        return $true
    }

    if ($normalized -imatch '^SYSTEM\\CurrentControlSet\\Control\\Session Manager\\Environment(?:\\Path)?$') {
        return $true
    }

    return (Test-IsRegistryEnvironmentProviderPath $normalized)
}

function Get-MemberName {
    param($Invocation)
    $member = $Invocation.Member
    $literal = Get-LiteralText $member
    if ($null -ne $literal) {
        return $literal
    }

    return [string]$member.Extent.Text
}

function Test-AstOpensEnvironmentKeyRaw {
    param($Node)
    if ($null -eq $Node) {
        return $false
    }

    $calls = New-Object System.Collections.Generic.List[object]
    if ($Node -is [System.Management.Automation.Language.InvokeMemberExpressionAst]) {
        $calls.Add($Node)
    }

    foreach ($nested in $Node.FindAll({ param($item) $item -is [System.Management.Automation.Language.InvokeMemberExpressionAst] }, $true)) {
        $calls.Add($nested)
    }

    foreach ($call in $calls) {
        if ((Get-MemberName $call) -ine 'OpenSubKey') {
            continue
        }

        if ($call.Arguments.Count -lt 1) {
            continue
        }

        $subKey = Get-LiteralText $call.Arguments[0]
        if ($null -eq $subKey) {
            $subKey = [string]$call.Arguments[0].Extent.Text
        }

        if (Test-IsRegistryEnvironmentSubKeyArgument $subKey) {
            return $true
        }
    }

    return $false
}

function Test-AstTargetsDotnet {
    param($Node, $Context, [int]$Line, [int]$Depth = 0)
    if ($null -eq $Node -or $Depth -gt 8) {
        return $false
    }

    $literal = Get-LiteralText $Node
    if ($null -ne $literal) {
        return (Test-IsDotnetCommandName $literal)
    }

    if ($Node -is [System.Management.Automation.Language.VariableExpressionAst]) {
        if ($null -eq $Context) {
            return $false
        }

        $name = $Node.VariablePath.UserPath.ToLowerInvariant()
        $assignment = Get-LatestAssignment $Context $name $Line
        $guard = 0
        while ($null -ne $assignment -and $assignment.Kind -eq 'variable' -and $guard -lt 8) {
            $assignment = Get-LatestAssignment $Context $assignment.SourceVariable $assignment.Line
            $guard++
        }

        if ($null -eq $assignment) {
            # 未在当前脚本内找到赋值时，变量名含 dotnet（如 $dotnetExe）也按间接调用处理，避免漏检。
            return ($name -match 'dotnet')
        }

        if ($assignment.Kind -eq 'dotnet') {
            return $true
        }

        if ($assignment.Kind -eq 'literal') {
            return (Test-IsDotnetCommandName $assignment.Literal)
        }

        return ($name -match 'dotnet')
    }

    return (Test-AstContainsGetCommandDotnetRaw $Node $Context $Line ($Depth + 1))
}

function Test-IsEnvironmentTypeExpression {
    param($Expression)
    if ($null -eq $Expression) {
        return $false
    }

    $text = ([string]$Expression.Extent.Text).Trim()
    return ($text -imatch '^\[?\s*(?:System\.)?Environment\s*\]?$')
}

function Resolve-EnvironmentTarget {
    param($Node, $Context, [int]$Line, [int]$Depth = 0)
    if ($null -eq $Node -or $Depth -gt 8) {
        return $null
    }

    $text = Resolve-NodeText $Node $Context $Line $Depth
    if ($null -ne $text) {
        $trimmed = $text.Trim().Trim("'", '"')
        if ($trimmed -match '^(?i)process$') {
            return 'Process'
        }

        if ($trimmed -match '^(?i)user$') {
            return 'User'
        }

        if ($trimmed -match '^(?i)machine$') {
            return 'Machine'
        }

        if ($trimmed -eq '0') {
            return 'Process'
        }

        if ($trimmed -eq '1') {
            return 'User'
        }

        if ($trimmed -eq '2') {
            return 'Machine'
        }

        if ($trimmed -imatch 'EnvironmentVariableTarget\s*\]\s*::\s*(Process|User|Machine)$') {
            $group = $Matches[1]
            if ($group -imatch '^process$') {
                return 'Process'
            }

            if ($group -imatch '^user$') {
                return 'User'
            }

            return 'Machine'
        }
    }

    $raw = [string]$Node.Extent.Text
    if ($raw -imatch 'EnvironmentVariableTarget\s*\]\s*::\s*(Process|User|Machine)\b') {
        $group = $Matches[1]
        if ($group -imatch '^process$') {
            return 'Process'
        }

        if ($group -imatch '^user$') {
            return 'User'
        }

        return 'Machine'
    }

    return $null
}

function Test-IsRegistryEnvKeyReference {
    param($Node, $Context, [int]$Line)
    if ($null -eq $Node) {
        return $false
    }

    if ($Node -is [System.Management.Automation.Language.VariableExpressionAst]) {
        if ($null -eq $Context) {
            return $false
        }

        $name = $Node.VariablePath.UserPath.ToLowerInvariant()
        $assignment = Get-LatestAssignment $Context $name $Line
        $guard = 0
        while ($null -ne $assignment -and $assignment.Kind -eq 'variable' -and $guard -lt 8) {
            $assignment = Get-LatestAssignment $Context $assignment.SourceVariable $assignment.Line
            $guard++
        }

        return ($null -ne $assignment -and $assignment.Kind -eq 'registry-env-key')
    }

    return (Test-AstOpensEnvironmentKeyRaw $Node)
}

function Get-CommandArgumentTexts {
    param($Command, $Context, [int]$Line)
    $texts = New-Object System.Collections.Generic.List[string]
    $elements = @($Command.CommandElements)
    for ($i = 1; $i -lt $elements.Count; $i++) {
        $element = $elements[$i]
        if ($element -is [System.Management.Automation.Language.CommandParameterAst]) {
            if ($null -ne $element.Argument) {
                $resolved = Resolve-NodeText $element.Argument $Context $Line 0
                if ($null -ne $resolved) {
                    $texts.Add($resolved)
                } else {
                    $texts.Add([string]$element.Argument.Extent.Text)
                }
            } else {
                $texts.Add([string]$element.Extent.Text)
            }

            continue
        }

        $resolved = Resolve-NodeText $element $Context $Line 0
        if ($null -ne $resolved) {
            $texts.Add($resolved)
        } else {
            $texts.Add([string]$element.Extent.Text)
        }
    }

    return @($texts.ToArray())
}

function Get-CmdLineTokens {
    param([string]$Line)
    $tokens = New-Object System.Collections.Generic.List[string]
    if ([string]::IsNullOrWhiteSpace($Line)) {
        return @()
    }

    foreach ($match in [regex]::Matches($Line, '"([^"]*)"|([^\s]+)')) {
        if ($match.Groups[1].Success) {
            $tokens.Add($match.Groups[1].Value)
        } else {
            $tokens.Add($match.Groups[2].Value)
        }
    }

    return @($tokens.ToArray())
}

function Get-CmdSegments {
    param([string]$Line)
    $segments = New-Object System.Collections.Generic.List[string]
    if ([string]::IsNullOrWhiteSpace($Line)) {
        return @()
    }

    $builder = New-Object System.Text.StringBuilder
    $inQuote = $false
    for ($i = 0; $i -lt $Line.Length; $i++) {
        $ch = [string]$Line[$i]
        if ($ch -eq '"') {
            $inQuote = -not $inQuote
            [void]$builder.Append($ch)
            continue
        }

        if (-not $inQuote -and ($ch -eq '&' -or $ch -eq '|')) {
            $segment = $builder.ToString().Trim()
            if ($segment.Length -gt 0) {
                $segments.Add($segment)
            }

            [void]$builder.Clear()
            continue
        }

        [void]$builder.Append($ch)
    }

    $segment = $builder.ToString().Trim()
    if ($segment.Length -gt 0) {
        $segments.Add($segment)
    }

    return @($segments.ToArray())
}

function Get-CmdCleanTokens {
    param([string]$Segment)
    $tokens = @(Get-CmdLineTokens $Segment)
    $cleaned = New-Object System.Collections.Generic.List[string]
    for ($i = 0; $i -lt $tokens.Count; $i++) {
        $token = [string]$tokens[$i]
        if ($i -eq 0) {
            while ($token.Length -gt 0 -and ($token.StartsWith('@') -or $token.StartsWith('('))) {
                $token = $token.Substring(1)
            }
        }

        $token = $token.TrimEnd(')')
        $token = $token.Trim().Trim('"')
        if ($token.Length -gt 0) {
            $cleaned.Add($token)
        }
    }

    return @($cleaned.ToArray())
}

function Test-CmdLineContainsDirectDotnet {
    param([string]$Line)
    if ([string]::IsNullOrWhiteSpace($Line)) {
        return $false
    }

    $pattern = '(?i)(^|[\s&|(])(?:"(?:[^"]*[\\/])?dotnet(?:\.exe)?"|(?:[^\s"&|(]*[\\/])?dotnet(?:\.exe)?)(?=\s|$|[&|)])'
    return ($Line -match $pattern)
}

function Test-CmdValueResolvesDotnet {
    param([string]$Value, $Variables)
    if ([string]::IsNullOrWhiteSpace($Value)) {
        return $false
    }

    $trimmed = $Value.Trim().Trim('"')
    if (Test-IsDotnetCommandName $trimmed) {
        return $true
    }

    if ($trimmed -match '^%([A-Za-z_][A-Za-z0-9_]*)%$') {
        $name = $Matches[1].ToLowerInvariant()
        if ($Variables.ContainsKey($name)) {
            return [bool]$Variables[$name]
        }
    }

    return $false
}

function Test-IsRegExeEnvironmentKey {
    param([string]$KeyPath)
    if ([string]::IsNullOrWhiteSpace($KeyPath)) {
        return $false
    }

    $normalized = ($KeyPath.Trim().Trim('"') -replace '/', '\').TrimEnd('\')
    if ($normalized -imatch '^(?:HKCU|HKEY_CURRENT_USER)\\Environment$') {
        return $true
    }

    if ($normalized -imatch '^(?:HKLM|HKEY_LOCAL_MACHINE)\\SYSTEM\\CurrentControlSet\\Control\\Session Manager\\Environment$') {
        return $true
    }

    return $false
}

function Get-SetxVariableNameFromTokens {
    param([string[]]$Tokens)
    $positional = New-Object System.Collections.Generic.List[string]
    $skipNext = $false
    foreach ($token in @($Tokens)) {
        $value = [string]$token
        if ($skipNext) {
            $skipNext = $false
            continue
        }

        if ($value -match '^[/-]([A-Za-z]+)$') {
            $switchName = $Matches[1].ToLowerInvariant()
            if ($switchName -in @('s', 'u', 'p', 'f', 'a')) {
                $skipNext = $true
            }

            continue
        }

        if ($value -match '^/') {
            continue
        }

        $positional.Add($value.Trim().Trim('"'))
    }

    if ($positional.Count -gt 0) {
        return $positional[0]
    }

    return $null
}

function Get-RegPathWriteReasonFromTokens {
    param([string[]]$Tokens)
    if (@($Tokens).Count -lt 2) {
        return $null
    }

    $operation = ([string]$Tokens[0]).Trim().ToLowerInvariant()
    if ($operation -notin @('add', 'delete')) {
        return $null
    }

    $keyPath = [string]$Tokens[1]
    if (-not (Test-IsRegExeEnvironmentKey $keyPath)) {
        return $null
    }

    for ($i = 2; $i -lt @($Tokens).Count; $i++) {
        $token = ([string]$Tokens[$i]).Trim()
        if ($token -ieq '/v' -and $i + 1 -lt @($Tokens).Count) {
            $valueName = ([string]$Tokens[$i + 1]).Trim().Trim('"')
            if ($valueName -ieq 'Path') {
                return "reg $operation 持久写入 PATH"
            }
        }

        if ($token -ieq '/ve') {
            return $null
        }
    }

    return $null
}

function Test-PowerShellInlinePersistentPathWriteText {
    param([string]$Text)
    if ([string]::IsNullOrWhiteSpace($Text)) {
        return $false
    }

    return ($Text -imatch "SetEnvironmentVariable\s*\([^)]*\bPath\b[^)]*(?:User|Machine)")
}

function Get-CmdSegmentPathWriteViolation {
    param([string[]]$Tokens)
    if (@($Tokens).Count -eq 0) {
        return $null
    }

    $executable = (Get-ExecutableLeafName ([string]$Tokens[0])).ToLowerInvariant()
    if ($executable -eq 'setx' -or $executable -eq 'setx.exe') {
        $arguments = @($Tokens | Select-Object -Skip 1)
        $variableName = Get-SetxVariableNameFromTokens $arguments
        if ($null -ne $variableName -and $variableName.Trim().Trim('"') -ieq 'Path') {
            return 'setx 持久写入 PATH'
        }

        return $null
    }

    if ($executable -eq 'reg' -or $executable -eq 'reg.exe') {
        $arguments = @($Tokens | Select-Object -Skip 1)
        return (Get-RegPathWriteReasonFromTokens $arguments)
    }

    if ($executable -in @('powershell', 'powershell.exe', 'pwsh', 'pwsh.exe')) {
        $text = $Tokens -join ' '
        if (Test-PowerShellInlinePersistentPathWriteText $text) {
            return '内联 PowerShell 持久写入 User/Machine PATH'
        }
    }

    return $null
}

function Get-CmdScriptAnalysisFromLines {
    param([string[]]$Lines)
    $guardLines = New-Object System.Collections.Generic.List[int]
    $dotnetDetails = New-Object System.Collections.Generic.List[object]
    $writes = New-Object System.Collections.Generic.List[object]
    $dotnetVars = @{}

    for ($i = 0; $i -lt $Lines.Count; $i++) {
        $line = [string]$Lines[$i]
        $lineNo = $i + 1
        if ($line -match '^\s*(rem\b|::)') {
            continue
        }

        if ($line -imatch '^\s*@?set\s+(?:"DOTNET_ADD_GLOBAL_TOOLS_TO_PATH=false"|DOTNET_ADD_GLOBAL_TOOLS_TO_PATH=false)(?=\s*(?:&&|\|\||&|\||>|$))') {
            $guardLines.Add($lineNo)
        }

        if (Test-CmdLineContainsDirectDotnet $line) {
            $dotnetDetails.Add([pscustomobject]@{ Line = $lineNo; Reason = '直接调用' })
        }

        $segments = @(Get-CmdSegments $line)
        foreach ($segment in $segments) {
            $tokens = @(Get-CmdCleanTokens $segment)
            if ($tokens.Count -eq 0) {
                continue
            }

            if ($tokens[0] -ieq 'set' -and $tokens.Count -ge 2) {
                $assignmentToken = [string]$tokens[1]
                if ($assignmentToken -notmatch '^/') {
                    if ($assignmentToken -match '^([A-Za-z_][A-Za-z0-9_]*)=(.*)$') {
                        $variableName = $Matches[1].ToLowerInvariant()
                        $variableValue = $Matches[2]
                        if (Test-CmdValueResolvesDotnet $variableValue $dotnetVars) {
                            $dotnetVars[$variableName] = $true
                        } else {
                            $dotnetVars.Remove($variableName)
                        }
                    }
                }
            }

            $execTokens = $tokens
            if ($execTokens.Count -ge 2 -and $execTokens[0] -ieq 'call') {
                $execTokens = @($execTokens | Select-Object -Skip 1)
            }

            if ($execTokens.Count -gt 0) {
                $firstToken = [string]$execTokens[0]
                if ($firstToken -match '^%([A-Za-z_][A-Za-z0-9_]*)%$' -or $firstToken -match '^!([A-Za-z_][A-Za-z0-9_]*)!$') {
                    $variableName = $Matches[1].ToLowerInvariant()
                    if (($dotnetVars.ContainsKey($variableName) -and [bool]$dotnetVars[$variableName]) -or $variableName -match 'dotnet') {
                        $dotnetDetails.Add([pscustomobject]@{ Line = $lineNo; Reason = "变量间接调用（$firstToken）" })
                    }
                }
            }

            $writeReason = Get-CmdSegmentPathWriteViolation $tokens
            if ($null -ne $writeReason) {
                $writes.Add([pscustomobject]@{ Line = $lineNo; Reason = $writeReason })
            }
        }
    }

    $uniqueDetails = New-Object System.Collections.Generic.List[object]
    $seen = @{}
    foreach ($detail in $dotnetDetails) {
        $key = "$($detail.Line)|$($detail.Reason)"
        if (-not $seen.ContainsKey($key)) {
            $seen[$key] = $true
            $uniqueDetails.Add($detail)
        }
    }

    return [pscustomobject]@{
        ParseErrors = @()
        DotnetLines = @($uniqueDetails | ForEach-Object { $_.Line } | Sort-Object -Unique)
        DotnetDetails = @($uniqueDetails.ToArray())
        TopLevelGuardLines = @($guardLines.ToArray() | Sort-Object -Unique)
        OtherAssignments = @()
        PersistentPathWrites = @($writes.ToArray())
        AllowSameLineGuard = $true
    }
}

function Get-CmdScriptAnalysis {
    param([string]$Path)
    $lines = @(Get-Content -LiteralPath $Path -Encoding utf8)
    return (Get-CmdScriptAnalysisFromLines -Lines $lines)
}

function Get-CmdScriptAnalysisFromText {
    param([string]$Text)
    $lines = @($Text -split "\r?\n")
    return (Get-CmdScriptAnalysisFromLines -Lines $lines)
}

function Get-PsScriptContext {
    param($Ast)
    $assignments = New-Object System.Collections.Generic.List[object]
    $assignmentNodes = @($Ast.FindAll({ param($node) $node -is [System.Management.Automation.Language.AssignmentStatementAst] }, $true))
    foreach ($assignment in $assignmentNodes) {
        $left = $assignment.Left
        if ($left -isnot [System.Management.Automation.Language.VariableExpressionAst]) {
            continue
        }

        $leftName = $left.VariablePath.UserPath.ToLowerInvariant()
        if ([string]::IsNullOrWhiteSpace($leftName)) {
            continue
        }

        if ($leftName -match '^env:') {
            continue
        }

        $right = $assignment.Right
        $record = [pscustomobject]@{
            Name = $leftName
            Line = $assignment.Extent.StartLineNumber
            Kind = 'unknown'
            Literal = $null
            SourceVariable = $null
        }
        $literal = Get-LiteralText $right
        if ($null -ne $literal) {
            $record.Kind = 'literal'
            $record.Literal = $literal
        } elseif ($right -is [System.Management.Automation.Language.MemberExpressionAst] -and ([string]$right.Extent.Text) -match 'EnvironmentVariableTarget\s*\]\s*::\s*(Process|User|Machine)') {
            $record.Kind = 'literal'
            $record.Literal = [string]$right.Extent.Text
        } elseif ($right -is [System.Management.Automation.Language.VariableExpressionAst]) {
            $record.Kind = 'variable'
            $record.SourceVariable = $right.VariablePath.UserPath.ToLowerInvariant()
        } elseif (Test-AstContainsGetCommandDotnetRaw $right) {
            $record.Kind = 'dotnet'
        } elseif (Test-AstOpensEnvironmentKeyRaw $right) {
            $record.Kind = 'registry-env-key'
        }

        $assignments.Add($record)
    }

    $context = [pscustomobject]@{
        Assignments = @($assignments.ToArray())
        Aliases = @{}
    }

    $commands = @($Ast.FindAll({ param($node) $node -is [System.Management.Automation.Language.CommandAst] }, $true))
    foreach ($command in $commands) {
        $info = Get-CommandCallInfo $command
        $name = [string]$info.Name
        if ($name -notmatch '^(Set-Alias|New-Alias|sal|nal)$') {
            continue
        }

        $aliasNameNode = $null
        $aliasValueNode = $null
        if ($info.Named.ContainsKey('name')) {
            $aliasNameNode = $info.Named['name']
        } elseif ($info.Positional.Count -gt 0) {
            $aliasNameNode = $info.Positional[0]
        }

        if ($info.Named.ContainsKey('value')) {
            $aliasValueNode = $info.Named['value']
        } elseif ($info.Positional.Count -gt 1) {
            $aliasValueNode = $info.Positional[1]
        }

        if ($null -eq $aliasNameNode -or $null -eq $aliasValueNode) {
            continue
        }

        $line = $command.Extent.StartLineNumber
        $aliasName = Resolve-NodeText $aliasNameNode $context $line 0
        if ([string]::IsNullOrWhiteSpace($aliasName)) {
            continue
        }

        if (Test-AstTargetsDotnet $aliasValueNode $context $line 0) {
            $context.Aliases[$aliasName.Trim().ToLowerInvariant()] = $true
        }
    }

    return $context
}

function Get-PsPersistentPathWriteViolations {
    param($Ast, $Context)
    $violations = New-Object System.Collections.Generic.List[object]

    $invocations = @($Ast.FindAll({ param($node) $node -is [System.Management.Automation.Language.InvokeMemberExpressionAst] }, $true))
    foreach ($invocation in $invocations) {
        $memberName = Get-MemberName $invocation
        $line = $invocation.Extent.StartLineNumber
        if ($memberName -ieq 'SetEnvironmentVariable' -and $invocation.Static -and (Test-IsEnvironmentTypeExpression $invocation.Expression)) {
            $arguments = @($invocation.Arguments)
            if ($arguments.Count -ge 2) {
                $variableName = Resolve-NodeText $arguments[0] $Context $line 0
                if ($null -ne $variableName -and $variableName.Trim().Trim("'", '"') -ieq 'Path') {
                    $target = 'Process'
                    if ($arguments.Count -ge 3) {
                        $target = Resolve-EnvironmentTarget $arguments[2] $Context $line 0
                    }

                    if ($target -in @('User', 'Machine')) {
                        $violations.Add([pscustomobject]@{
                            Line = $line
                            Reason = "[Environment]::SetEnvironmentVariable 持久写入 $target PATH"
                        })
                    }
                }
            }
        } elseif (@('setvalue', 'deletevalue') -contains $memberName.ToLowerInvariant() -and $invocation.Arguments.Count -ge 1) {
            $receiver = $invocation.Expression
            if (Test-IsRegistryEnvKeyReference $receiver $Context $line) {
                $valueName = Resolve-NodeText $invocation.Arguments[0] $Context $line 0
                if ($null -ne $valueName -and $valueName.Trim().Trim("'", '"') -ieq 'Path') {
                    $violations.Add([pscustomobject]@{
                        Line = $line
                        Reason = "注册表项 $memberName 持久写入 PATH"
                    })
                }
            }
        }
    }

    $commands = @($Ast.FindAll({ param($node) $node -is [System.Management.Automation.Language.CommandAst] }, $true))
    foreach ($command in $commands) {
        $line = $command.Extent.StartLineNumber
        $info = Get-CommandCallInfo $command
        $leaf = (Get-ExecutableLeafName ([string]$info.Name)).ToLowerInvariant()
        if ($leaf -eq 'setx' -or $leaf -eq 'setx.exe') {
            $argumentTexts = @(Get-CommandArgumentTexts $command $Context $line)
            $variableName = Get-SetxVariableNameFromTokens $argumentTexts
            if ($null -ne $variableName -and $variableName.Trim().Trim('"') -ieq 'Path') {
                $violations.Add([pscustomobject]@{ Line = $line; Reason = 'setx 持久写入 PATH' })
            }

            continue
        }

        if ($leaf -eq 'reg' -or $leaf -eq 'reg.exe') {
            $argumentTexts = @(Get-CommandArgumentTexts $command $Context $line)
            $regReason = Get-RegPathWriteReasonFromTokens $argumentTexts
            if ($null -ne $regReason) {
                $violations.Add([pscustomobject]@{ Line = $line; Reason = $regReason })
            }

            continue
        }

        if ($script:RegistryPathWriterCommands.ContainsKey($leaf)) {
            $pathNode = $null
            if ($info.Named.ContainsKey('literalpath')) {
                $pathNode = $info.Named['literalpath']
            } elseif ($info.Named.ContainsKey('path')) {
                $pathNode = $info.Named['path']
            } elseif ($info.Positional.Count -gt 0) {
                $pathNode = $info.Positional[0]
            }

            $pathText = $null
            if ($null -ne $pathNode) {
                $pathText = Resolve-NodeText $pathNode $Context $line 0
            }

            if ($null -ne $pathText -and (Test-IsRegistryEnvironmentProviderPath $pathText)) {
                if (Test-IsRegistryEnvironmentValuePath $pathText) {
                    $violations.Add([pscustomobject]@{ Line = $line; Reason = "$leaf 持久写入注册表 PATH 值" })
                } elseif ($script:RegistryPathWriterCommands[$leaf] -eq 'property') {
                    $nameNode = $null
                    if ($info.Named.ContainsKey('name')) {
                        $nameNode = $info.Named['name']
                    } elseif ($info.Positional.Count -gt 1) {
                        $nameNode = $info.Positional[1]
                    }

                    $propertyName = $null
                    if ($null -ne $nameNode) {
                        $propertyName = Resolve-NodeText $nameNode $Context $line 0
                    }

                    if ($null -ne $propertyName -and $propertyName.Trim().Trim("'", '"') -ieq 'Path') {
                        $violations.Add([pscustomobject]@{ Line = $line; Reason = "$leaf 持久写入注册表 Environment\Path" })
                    }
                } else {
                    $violations.Add([pscustomobject]@{ Line = $line; Reason = "$leaf 修改注册表 Environment 键" })
                }
            }

            continue
        }

        if ($leaf -eq 'cmd' -or $leaf -eq 'cmd.exe') {
            $tail = Get-CmdTailFromPSCommand $command
            if (-not [string]::IsNullOrWhiteSpace($tail)) {
                $cmdAnalysis = Get-CmdScriptAnalysisFromText -Text $tail
                foreach ($write in @($cmdAnalysis.PersistentPathWrites)) {
                    $violations.Add([pscustomobject]@{ Line = $line; Reason = "cmd 间接调用：$($write.Reason)" })
                }
            }

            continue
        }

        if ($leaf -eq 'invoke-expression' -or $leaf -eq 'iex') {
            $argumentNode = $null
            if ($info.Positional.Count -gt 0) {
                $argumentNode = $info.Positional[0]
            } elseif ($info.Named.ContainsKey('command')) {
                $argumentNode = $info.Named['command']
            }

            $text = $null
            if ($null -ne $argumentNode) {
                $text = Resolve-NodeText $argumentNode $Context $line 0
            }

            if (-not [string]::IsNullOrWhiteSpace($text)) {
                $cmdAnalysis = Get-CmdScriptAnalysisFromText -Text $text
                foreach ($write in @($cmdAnalysis.PersistentPathWrites)) {
                    $violations.Add([pscustomobject]@{ Line = $line; Reason = "Invoke-Expression 间接调用：$($write.Reason)" })
                }

                if (Test-PowerShellInlinePersistentPathWriteText $text) {
                    $violations.Add([pscustomobject]@{ Line = $line; Reason = 'Invoke-Expression 内联持久写入 User/Machine PATH' })
                }
            }
        }
    }

    return @($violations.ToArray())
}

function Get-CmdTailFromPSCommand {
    param($Command)
    $elements = @($Command.CommandElements)
    for ($i = 1; $i -lt $elements.Count; $i++) {
        $literal = Get-LiteralText $elements[$i]
        if ($null -ne $literal -and ($literal -ieq '/c' -or $literal -ieq '/k')) {
            $parts = New-Object System.Collections.Generic.List[string]
            for ($j = $i + 1; $j -lt $elements.Count; $j++) {
                $partLiteral = Get-LiteralText $elements[$j]
                if ($null -ne $partLiteral) {
                    $parts.Add($partLiteral)
                } else {
                    $parts.Add([string]$elements[$j].Extent.Text)
                }
            }

            return ($parts -join ' ')
        }
    }

    return $null
}

function Get-DotnetInvocationDetail {
    param($Command, $Context)
    $elements = @($Command.CommandElements)
    if ($elements.Count -eq 0) {
        return $null
    }

    $line = $Command.Extent.StartLineNumber
    $info = Get-CommandCallInfo $Command
    $name = [string]$info.Name
    if (Test-IsDotnetCommandName $name) {
        return '直接调用'
    }

    if (-not [string]::IsNullOrWhiteSpace($name)) {
        $lowerName = $name.Trim().ToLowerInvariant()
        if ($Context.Aliases.ContainsKey($lowerName)) {
            return "别名间接调用（$name）"
        }
    }

    if ([string]$Command.InvocationOperator -eq 'Ampersand') {
        if (Test-AstTargetsDotnet $elements[0] $Context $line 0) {
            return '调用运算符 & 间接调用'
        }
    } elseif ([string]::IsNullOrWhiteSpace($name)) {
        if (Test-AstTargetsDotnet $elements[0] $Context $line 0) {
            return '间接调用'
        }
    }

    $leaf = (Get-ExecutableLeafName $name).ToLowerInvariant()
    if ($leaf -in @('start-process', 'saps', 'start')) {
        $targetNode = $null
        if ($info.Named.ContainsKey('filepath')) {
            $targetNode = $info.Named['filepath']
        } elseif ($info.Positional.Count -gt 0) {
            $targetNode = $info.Positional[0]
        }

        if ($null -ne $targetNode -and (Test-AstTargetsDotnet $targetNode $Context $line 0)) {
            return 'Start-Process 间接调用'
        }
    }

    if ($leaf -eq 'cmd' -or $leaf -eq 'cmd.exe') {
        $tail = Get-CmdTailFromPSCommand $Command
        if (-not [string]::IsNullOrWhiteSpace($tail)) {
            $cmdAnalysis = Get-CmdScriptAnalysisFromText -Text $tail
            if (@($cmdAnalysis.DotnetLines).Count -gt 0) {
                return 'cmd /c 间接调用'
            }
        }
    }

    if ($leaf -eq 'invoke-expression' -or $leaf -eq 'iex') {
        $argumentNode = $null
        if ($info.Positional.Count -gt 0) {
            $argumentNode = $info.Positional[0]
        } elseif ($info.Named.ContainsKey('command')) {
            $argumentNode = $info.Named['command']
        }

        if ($null -ne $argumentNode) {
            $text = Resolve-NodeText $argumentNode $Context $line 0
            if (-not [string]::IsNullOrWhiteSpace($text)) {
                $cmdAnalysis = Get-CmdScriptAnalysisFromText -Text $text
                if (@($cmdAnalysis.DotnetLines).Count -gt 0) {
                    return 'Invoke-Expression 间接调用'
                }
            }
        }
    }

    return $null
}

function Get-PsAstAnalysis {
    param($Ast, $Errors)
    if ($Errors -and $Errors.Count -gt 0) {
        return [pscustomobject]@{
            ParseErrors = @($Errors)
            DotnetLines = @()
            DotnetDetails = @()
            TopLevelGuardLines = @()
            OtherAssignments = @()
            PersistentPathWrites = @()
            AllowSameLineGuard = $false
        }
    }

    $guardLines = New-Object System.Collections.Generic.List[int]
    $otherAssignments = New-Object System.Collections.Generic.List[object]
    $assignmentNodes = @($Ast.FindAll({ param($node) $node -is [System.Management.Automation.Language.AssignmentStatementAst] }, $true))
    foreach ($assignment in $assignmentNodes) {
        if ($assignment.Left.Extent.Text -notmatch '^\$env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH$') {
            continue
        }

        $isTopLevel = ($assignment.Parent -is [System.Management.Automation.Language.NamedBlockAst]) -and
            ($assignment.Parent.Parent -is [System.Management.Automation.Language.ScriptBlockAst]) -and
            ($null -eq $assignment.Parent.Parent.Parent)
        $value = Get-LiteralText $assignment.Right
        if ($isTopLevel -and $null -ne $value -and $value -ieq 'false') {
            $guardLines.Add($assignment.Extent.StartLineNumber)
        } else {
            $otherAssignments.Add([pscustomobject]@{
                Line = $assignment.Extent.StartLineNumber
                Text = $assignment.Extent.Text.Trim()
            })
        }
    }

    $context = Get-PsScriptContext $Ast
    $dotnetDetails = New-Object System.Collections.Generic.List[object]
    $commands = @($Ast.FindAll({ param($node) $node -is [System.Management.Automation.Language.CommandAst] }, $true))
    foreach ($command in $commands) {
        $detail = Get-DotnetInvocationDetail $command $context
        if ($null -ne $detail) {
            $dotnetDetails.Add([pscustomobject]@{
                Line = $command.Extent.StartLineNumber
                Reason = $detail
            })
        }
    }

    $uniqueDetails = New-Object System.Collections.Generic.List[object]
    $seen = @{}
    foreach ($detail in $dotnetDetails) {
        $key = "$($detail.Line)|$($detail.Reason)"
        if (-not $seen.ContainsKey($key)) {
            $seen[$key] = $true
            $uniqueDetails.Add($detail)
        }
    }

    $violations = Get-PsPersistentPathWriteViolations $Ast $context
    return [pscustomobject]@{
        ParseErrors = @()
        DotnetLines = @($uniqueDetails | ForEach-Object { $_.Line } | Sort-Object -Unique)
        DotnetDetails = @($uniqueDetails.ToArray())
        TopLevelGuardLines = @($guardLines.ToArray() | Sort-Object -Unique)
        OtherAssignments = @($otherAssignments.ToArray())
        PersistentPathWrites = @($violations)
        AllowSameLineGuard = $false
    }
}

function Get-PsScriptAnalysis {
    param([string]$Path)
    $tokens = $null
    $errors = $null
    $ast = [System.Management.Automation.Language.Parser]::ParseFile($Path, [ref]$tokens, [ref]$errors)
    return (Get-PsAstAnalysis $ast $errors)
}

function Get-PsScriptAnalysisFromText {
    param([string]$Text)
    $tokens = $null
    $errors = $null
    $ast = [System.Management.Automation.Language.Parser]::ParseInput($Text, [ref]$tokens, [ref]$errors)
    return (Get-PsAstAnalysis $ast $errors)
}

function Get-AnalysisFindings {
    param([string]$RelativePath, $Analysis)
    $passes = New-Object System.Collections.Generic.List[string]
    $failures = New-Object System.Collections.Generic.List[string]
    if (@($Analysis.ParseErrors).Count -gt 0) {
        $failures.Add("$RelativePath 解析失败：$($Analysis.ParseErrors[0].Message)")
        return [pscustomobject]@{ Passes = @(); Failures = @($failures.ToArray()) }
    }

    foreach ($bad in @($Analysis.OtherAssignments)) {
        $failures.Add("$RelativePath 第 $($bad.Line) 行存在非顶层字面量 false 的赋值：$($bad.Text)")
    }

    foreach ($write in @($Analysis.PersistentPathWrites)) {
        $failures.Add("$RelativePath 第 $($write.Line) 行禁止持久写 PATH：$($write.Reason)")
    }

    if (@($Analysis.DotnetLines).Count -eq 0) {
        return [pscustomobject]@{ Passes = @($passes.ToArray()); Failures = @($failures.ToArray()) }
    }

    $firstDotnet = (@($Analysis.DotnetLines) | Measure-Object -Minimum).Minimum
    $reasons = @($Analysis.DotnetDetails | Where-Object { $_.Line -eq $firstDotnet } | ForEach-Object { $_.Reason } | Select-Object -Unique)
    $reasonText = ''
    if ($reasons.Count -gt 0) {
        $reasonText = '，' + ($reasons -join '、')
    }

    $allowSameLineGuard = $false
    if ($null -ne $Analysis.PSObject.Properties['AllowSameLineGuard']) {
        $allowSameLineGuard = [bool]$Analysis.AllowSameLineGuard
    }

    $guardLine = @($Analysis.TopLevelGuardLines | Where-Object {
        if ($allowSameLineGuard) { $_ -le $firstDotnet } else { $_ -lt $firstDotnet }
    }) | Select-Object -First 1
    if ($null -ne $guardLine) {
        $passes.Add("$RelativePath 首次 dotnet 调用行 $firstDotnet$reasonText，顶层保护行 $guardLine")
    } else {
        if (@($Analysis.TopLevelGuardLines).Count -gt 0) {
            $note = "顶层保护行 $($Analysis.TopLevelGuardLines -join ',') 晚于首次 dotnet 调用"
        } else {
            $note = "缺少顶层显式 `$env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = 'false'"
        }

        $failures.Add("$RelativePath 首次 dotnet 调用行 $firstDotnet$reasonText 之前缺少保护（$note）")
    }

    return [pscustomobject]@{ Passes = @($passes.ToArray()); Failures = @($failures.ToArray()) }
}

if ([string]::IsNullOrWhiteSpace($RepoRoot)) {
    $RepoRoot = Split-Path $PSScriptRoot -Parent
}

$RepoRoot = [System.IO.Path]::GetFullPath($RepoRoot)
$selfPath = [System.IO.Path]::GetFullPath($PSCommandPath)
if (-not (Test-Path -LiteralPath $RepoRoot -PathType Container)) {
    throw "仓库根不存在：$RepoRoot"
}

# ---------------------------------------------------------------------------
# 静态负例/正例自检（内存解析，不落盘）
# ---------------------------------------------------------------------------
$selfTestCases = @(
    [pscustomobject]@{ Name = 'PS 直接 dotnet 无保护'; Kind = 'ps'; ExpectFail = $true; Pattern = '缺少保护'; Text = @'
dotnet test
'@ },
    [pscustomobject]@{ Name = 'PS 直接 dotnet 有顶层保护'; Kind = 'ps'; ExpectFail = $false; ExpectDotnet = $true; Text = @'
$env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = 'false'
dotnet test
'@ },
    [pscustomobject]@{ Name = 'PS 变量间接调用 dotnet 无保护'; Kind = 'ps'; ExpectFail = $true; Pattern = '间接'; Text = @'
$dotnetExe = 'dotnet.exe'
& $dotnetExe test
'@ },
    [pscustomobject]@{ Name = 'PS 变量间接调用 dotnet 有保护'; Kind = 'ps'; ExpectFail = $false; ExpectDotnet = $true; Text = @'
$env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = 'false'
$dotnetExe = 'dotnet.exe'
& $dotnetExe test
'@ },
    [pscustomobject]@{ Name = 'PS 未赋值 dotnet 变量名间接调用无保护'; Kind = 'ps'; ExpectFail = $true; Pattern = '间接'; Text = @'
& $dotnetExe test
'@ },
    [pscustomobject]@{ Name = 'PS 别名间接调用 dotnet 无保护'; Kind = 'ps'; ExpectFail = $true; Pattern = '别名'; Text = @'
Set-Alias dn dotnet
dn test
'@ },
    [pscustomobject]@{ Name = 'PS Start-Process 调用 dotnet 无保护'; Kind = 'ps'; ExpectFail = $true; Pattern = 'Start-Process'; Text = @'
Start-Process -FilePath 'dotnet' -ArgumentList 'test'
'@ },
    [pscustomobject]@{ Name = 'PS Get-Command 间接调用 dotnet 无保护'; Kind = 'ps'; ExpectFail = $true; Pattern = 'Get-Command'; Text = @'
& (Get-Command dotnet).Source test
'@ },
    [pscustomobject]@{ Name = 'PS Invoke-Expression 间接调用 dotnet 无保护'; Kind = 'ps'; ExpectFail = $true; Pattern = 'Invoke-Expression'; Text = @'
Invoke-Expression 'dotnet test'
'@ },
    [pscustomobject]@{ Name = 'PS cmd /c 间接调用 dotnet 无保护'; Kind = 'ps'; ExpectFail = $true; Pattern = 'cmd'; Text = @'
cmd /c 'dotnet test'
'@ },
    [pscustomobject]@{ Name = 'PS 持久写用户 PATH 被拒'; Kind = 'ps'; ExpectFail = $true; Pattern = 'SetEnvironmentVariable'; Text = @'
[Environment]::SetEnvironmentVariable('Path', $p, 'User')
'@ },
    [pscustomobject]@{ Name = 'PS 持久写机器 PATH 枚举被拒'; Kind = 'ps'; ExpectFail = $true; Pattern = 'SetEnvironmentVariable'; Text = @'
[System.Environment]::SetEnvironmentVariable('PATH', $p, [EnvironmentVariableTarget]::Machine)
'@ },
    [pscustomobject]@{ Name = 'PS 变量目标范围 User 被拒'; Kind = 'ps'; ExpectFail = $true; Pattern = 'SetEnvironmentVariable'; Text = @'
$scope = 'User'
[Environment]::SetEnvironmentVariable('Path', $p, $scope)
'@ },
    [pscustomobject]@{ Name = 'PS 变量目标范围 Process 合法'; Kind = 'ps'; ExpectFail = $false; Text = @'
$scope = 'Process'
[Environment]::SetEnvironmentVariable('Path', $p, $scope)
'@ },
    [pscustomobject]@{ Name = 'PS 进程级 PATH 设置合法'; Kind = 'ps'; ExpectFail = $false; Text = @'
[Environment]::SetEnvironmentVariable('Path', $p, 'Process')
'@ },
    [pscustomobject]@{ Name = 'PS 缺省范围按 Process 合法'; Kind = 'ps'; ExpectFail = $false; Text = @'
[Environment]::SetEnvironmentVariable('Path', $p)
'@ },
    [pscustomobject]@{ Name = 'PS $env:Path 进程变量赋值合法'; Kind = 'ps'; ExpectFail = $false; Text = @'
$env:Path = 'E:\tools;' + $env:Path
'@ },
    [pscustomobject]@{ Name = 'PS 读取用户 PATH 合法'; Kind = 'ps'; ExpectFail = $false; Text = @'
[Environment]::GetEnvironmentVariable('Path', 'User')
'@ },
    [pscustomobject]@{ Name = 'PS Get-ItemProperty 只读注册表合法'; Kind = 'ps'; ExpectFail = $false; Text = @'
Get-ItemProperty -Path 'HKCU:\Environment' -Name Path
'@ },
    [pscustomobject]@{ Name = 'PS Set-ItemProperty 写注册表 PATH 被拒'; Kind = 'ps'; ExpectFail = $true; Pattern = 'Set-ItemProperty'; Text = @'
Set-ItemProperty -Path 'HKCU:\Environment' -Name Path -Value $p
'@ },
    [pscustomobject]@{ Name = 'PS Set-ItemProperty 写非 Path 值不误报'; Kind = 'ps'; ExpectFail = $false; Text = @'
Set-ItemProperty -Path 'HKCU:\Environment' -Name 'OtherValue' -Value $p
'@ },
    [pscustomobject]@{ Name = 'PS setx PATH 被拒'; Kind = 'ps'; ExpectFail = $true; Pattern = 'setx'; Text = @'
setx PATH '%PATH%;E:\tools' /M
'@ },
    [pscustomobject]@{ Name = 'PS setx 非 PATH 不误报'; Kind = 'ps'; ExpectFail = $false; Text = @'
setx FOO bar
'@ },
    [pscustomobject]@{ Name = 'PS reg add Path 被拒'; Kind = 'ps'; ExpectFail = $true; Pattern = 'reg add'; Text = @'
reg add 'HKCU\Environment' /v Path /d 'E:\tools' /f
'@ },
    [pscustomobject]@{ Name = 'PS reg query 只读合法'; Kind = 'ps'; ExpectFail = $false; Text = @'
reg query 'HKCU\Environment' /v Path
'@ },
    [pscustomobject]@{ Name = 'PS cmd /c setx PATH 被拒'; Kind = 'ps'; ExpectFail = $true; Pattern = 'setx'; Text = @'
cmd /c 'setx PATH E:\tools'
'@ },
    [pscustomobject]@{ Name = 'PS 注册表键 SetValue Path 被拒'; Kind = 'ps'; ExpectFail = $true; Pattern = '注册表'; Text = @'
$key = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey('Environment', $true)
$key.SetValue('Path', $p)
'@ },
    [pscustomobject]@{ Name = 'PS 注册表键 GetValue 只读合法'; Kind = 'ps'; ExpectFail = $false; Text = @'
$key = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey('Environment', $false)
$value = $key.GetValue('Path', $null, [Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames)
'@ },
    [pscustomobject]@{ Name = 'CMD 直接 dotnet 无保护'; Kind = 'cmd'; ExpectFail = $true; Pattern = '缺少保护'; Text = @'
dotnet test
'@ },
    [pscustomobject]@{ Name = 'CMD 合法 && 同行保护与 dotnet'; Kind = 'cmd'; ExpectFail = $false; ExpectDotnet = $true; Text = @'
set "DOTNET_ADD_GLOBAL_TOOLS_TO_PATH=false" && dotnet test
'@ },
    [pscustomobject]@{ Name = 'CMD 变量间接调用 dotnet 无保护'; Kind = 'cmd'; ExpectFail = $true; Pattern = '间接'; Text = @'
set "DOTNET=dotnet"
%DOTNET% test
'@ },
    [pscustomobject]@{ Name = 'CMD 变量间接调用 dotnet 有保护'; Kind = 'cmd'; ExpectFail = $false; ExpectDotnet = $true; Text = @'
set "DOTNET_ADD_GLOBAL_TOOLS_TO_PATH=false"
set DOTNET=dotnet
call "%DOTNET%" test
'@ },
    [pscustomobject]@{ Name = 'CMD 未赋值 dotnet 变量名间接调用无保护'; Kind = 'cmd'; ExpectFail = $true; Pattern = '间接'; Text = @'
%DOTNET% test
'@ },
    [pscustomobject]@{ Name = 'CMD setx PATH 被拒'; Kind = 'cmd'; ExpectFail = $true; Pattern = 'setx'; Text = @'
setx PATH "%PATH%;E:\tools" /M
'@ },
    [pscustomobject]@{ Name = 'CMD set PATH 进程级合法'; Kind = 'cmd'; ExpectFail = $false; Text = @'
set PATH=%PATH%;E:\tools
'@ },
    [pscustomobject]@{ Name = 'CMD setx 非 PATH 不误报'; Kind = 'cmd'; ExpectFail = $false; Text = @'
setx FOO bar
'@ },
    [pscustomobject]@{ Name = 'CMD reg add Path 被拒'; Kind = 'cmd'; ExpectFail = $true; Pattern = 'reg add'; Text = @'
reg add "HKCU\Environment" /v Path /d "E:\tools" /f
'@ },
    [pscustomobject]@{ Name = 'CMD reg query 只读合法'; Kind = 'cmd'; ExpectFail = $false; Text = @'
reg query "HKCU\Environment" /v Path
'@ }
)

$selfTestFailures = New-Object System.Collections.Generic.List[string]
$selfTestPassed = 0
foreach ($case in $selfTestCases) {
    $analysis = $null
    if ($case.Kind -eq 'ps') {
        $analysis = Get-PsScriptAnalysisFromText -Text $case.Text
    } else {
        $analysis = Get-CmdScriptAnalysisFromText -Text $case.Text
    }

    $findings = Get-AnalysisFindings -RelativePath $case.Name -Analysis $analysis
    $allMessages = @($findings.Passes) + @($findings.Failures)
    $ok = $true
    if ($case.ExpectFail) {
        if (@($findings.Failures).Count -eq 0) {
            $ok = $false
        } elseif (-not [string]::IsNullOrWhiteSpace($case.Pattern)) {
            $ok = (($findings.Failures -join "`n") -imatch $case.Pattern)
        }
    } else {
        if (@($findings.Failures).Count -gt 0) {
            $ok = $false
        } elseif ($case.ExpectDotnet -and @($findings.Passes).Count -eq 0) {
            $ok = $false
        }
    }

    if ($ok) {
        $selfTestPassed++
    } else {
        $detail = '<无诊断输出>'
        if ($allMessages.Count -gt 0) {
            $detail = $allMessages -join ' / '
        }

        $selfTestFailures.Add("$($case.Name)：$detail")
    }
}

foreach ($selfTestFailure in $selfTestFailures) {
    Write-Host "[SELFTEST-FAIL] $selfTestFailure"
}
Write-Host "[SELFTEST] 静态负例/正例通过 $selfTestPassed / $($selfTestCases.Count) 项。"
if ($selfTestFailures.Count -gt 0) {
    Write-Host '静态自检失败：Test-DotnetPathGuard.ps1 的检测规则未达预期。'
    exit 1
}

# ---------------------------------------------------------------------------
# 仓库脚本扫描
# ---------------------------------------------------------------------------
$files = Get-ChildItem -LiteralPath $RepoRoot -Recurse -File -Force -Include *.ps1, *.psm1, *.cmd, *.bat |
    Where-Object { $_.FullName -notmatch '(?i)\\(\.git|lib|bin|obj|packages|node_modules|artifacts)\\' } |
    Where-Object { -not [string]::Equals([System.IO.Path]::GetFullPath($_.FullName), $selfPath, [System.StringComparison]::OrdinalIgnoreCase) } |
    Sort-Object FullName

$passes = New-Object System.Collections.Generic.List[string]
$failures = New-Object System.Collections.Generic.List[string]
$dotnetFileCount = 0

foreach ($file in $files) {
    $relative = [System.IO.Path]::GetRelativePath($RepoRoot, $file.FullName)
    $extension = $file.Extension.ToLowerInvariant()
    $analysis = $null
    if ($extension -in @('.ps1', '.psm1')) {
        $analysis = Get-PsScriptAnalysis -Path $file.FullName
    } else {
        $analysis = Get-CmdScriptAnalysis -Path $file.FullName
    }

    $findings = Get-AnalysisFindings -RelativePath $relative -Analysis $analysis
    foreach ($pass in @($findings.Passes)) {
        $passes.Add([string]$pass)
    }

    foreach ($failure in @($findings.Failures)) {
        $failures.Add([string]$failure)
    }

    if (@($analysis.DotnetLines).Count -gt 0) {
        $dotnetFileCount++
    }
}

foreach ($pass in $passes) {
    Write-Host "[PASS] $pass"
}

foreach ($failure in $failures) {
    Write-Host "[FAIL] $failure"
}

Write-Host "检查脚本 $($files.Count) 个，含 dotnet 调用 $dotnetFileCount 个，通过 $($passes.Count) 项，失败 $($failures.Count) 项。"
if ($failures.Count -gt 0) {
    Write-Host '防回归失败：所有调用 dotnet 的脚本入口必须在首次调用前顶层显式设置 DOTNET_ADD_GLOBAL_TOOLS_TO_PATH=false，且脚本不得持久写入用户/机器 PATH。'
    exit 1
}

Write-Host '防回归通过：所有 dotnet 脚本入口均有显式 PATH 自动追加保护，未发现持久写入 PATH 语句。'
exit 0