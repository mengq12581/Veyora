namespace Veyora.Station6418.Domain.Inspection
{
    /// <summary>
    /// 6418 锁前/锁后单孔判定状态码常量，与黄金基线及追溯归档口径严格一致。
    /// </summary>
    public static class StageCodes
    {
        public const string Ok = "OK";
        public const string Offset = "OFFSET";
        public const string Wrong = "WRONG";
        public const string Missing = "MISSING";
        public const string Invalid = "INVALID";
        public const string NoDatum = "NO_DATUM";
        public const string NoHole = "NO_HOLE";
        public const string Skip = "SKIP";
    }
}
