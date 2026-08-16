using System;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Data;

namespace videoBruteForce
{
    public partial class App : Application
    {
        private static readonly string CrashLogPath =
            Path.Combine(AppContext.BaseDirectory, "crash.log");

        protected override void OnStartup(StartupEventArgs e)
        {
            // 全局未处理异常捕获，避免闪退且写入日志
            AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            {
                try
                {
                    var ex = args.ExceptionObject as Exception;
                    File.AppendAllText(CrashLogPath,
                        $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] UnhandledException: {ex}\n\n");
                }
                catch { }
            };
            System.Threading.Tasks.TaskScheduler.UnobservedTaskException += (_, args) =>
            {
                try
                {
                    File.AppendAllText(CrashLogPath,
                        $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] UnobservedTaskException: {args.Exception}\n\n");
                    args.SetObserved(); // 标记已观察，防止进程终止
                }
                catch { }
            };
            DispatcherUnhandledException += (_, args) =>
            {
                try
                {
                    File.AppendAllText(CrashLogPath,
                        $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] DispatcherUnhandled: {args.Exception}\n\n");
                }
                catch { }
                args.Handled = true; // 不让 UI 线程崩溃
            };
            base.OnStartup(e);
        }
    }

    public class NullToVisibilityConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            return value == null ? Visibility.Visible : Visibility.Collapsed;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            throw new NotImplementedException();
        }
    }
}

