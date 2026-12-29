using System;
using System.Windows;

namespace PersonnelApp
{
    public partial class App : Application
    {
        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            // Global exception handler to catch silent/target invocation crashes and show inner exception details
            AppDomain.CurrentDomain.UnhandledException += (sender, args) =>
            {
                if (args.ExceptionObject is Exception ex)
                {
                    string errorMsg = ex.InnerException != null ? ex.InnerException.Message : ex.Message;
                    string stackTrace = ex.InnerException != null ? ex.InnerException.StackTrace : ex.StackTrace;

                    MessageBox.Show($"Crash Error: {errorMsg}\n\nStack Trace:\n{stackTrace}", 
                        "PersonnelApp Fatal Error", MessageBoxButton.OK, MessageBoxImage.Error);
                }
            };
        }
    }
}