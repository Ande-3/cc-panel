using System;
using System.Windows.Forms;

namespace MyClaudeLauncher;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        // 高 DPI 支持
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);

        // 兜底异常处理：未捕获异常弹窗提示，而不是静默崩溃
        Application.ThreadException += (_, e) => ShowFatalError(e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => ShowFatalError(e.ExceptionObject as Exception);

        Application.Run(new Form1());
    }

    private static void ShowFatalError(Exception? ex)
    {
        MessageBox.Show(
            "会话管理器发生未处理的错误：\n\n" + (ex?.Message ?? "未知错误") + "\n\n" +
            "如果问题持续出现，请删除 %APPDATA%\\MyClaudeLauncher\\session-manager.json 后重试。",
            "出错了",
            MessageBoxButtons.OK,
            MessageBoxIcon.Error);
    }
}
