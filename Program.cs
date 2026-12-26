using System;
using WinGovernor.Services.Storage;

namespace WinGovernor
{
    public static class Program
    {
        [STAThread]
        public static int Main(string[] args)
        {
            if (Array.Exists(args, static arg =>
                string.Equals(arg, StorageInventoryWorker.WorkerArgument, StringComparison.OrdinalIgnoreCase)))
            {
                return StorageInventoryWorker.RunFromStdIo();
            }

            var app = new App();
            app.InitializeComponent();
            return app.Run();
        }
    }
}
