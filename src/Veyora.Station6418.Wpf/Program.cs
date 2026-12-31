using System;
using Veyora.Station6418.Wpf.Runtime;

namespace Veyora.Station6418.Wpf
{
    internal static class Program
    {
        [STAThread]
        public static int Main(string[] args)
        {
            if (args.Length > 0 && string.Equals(args[0], "--inspect", StringComparison.Ordinal))
                return IsolatedInspectionWorker.Run(args);

            var app = new App(args);
            app.InitializeComponent();
            return app.Run();
        }
    }
}
