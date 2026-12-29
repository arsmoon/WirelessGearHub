using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Forms;
using WirelessGearHub.Services;

namespace WirelessGearHub.Views;

public partial class InstallerWindow : Window
{
    private readonly ExistingInstallInfo _existing;
    private bool _finished;

    public InstallerWindow()
    {
        InitializeComponent();
        Title = $"更新 / 安装向导 - {AppInfo.FullName}";
        ChangelogHeaderText.Text = $"{AppInfo.Version} 更新内容（原地升级，保留全部配置）";
        SourceInitialized += (_, _) => ThemeService.ApplyWindowChrome(this);

        _existing = InstallerEngine.DetectExistingInstall();
        InstallDirBox.Text = _existing.InstallDir;
        AutoStartChk.IsChecked = _existing.AutoStartEnabled;

        if (_existing.IsInstalled)
        {
            ModeBadgeText.Text = $"检测到 {_existing.InstalledVersion} → 升级至 {AppInfo.Version}";
            PathLabelText.Text = "已定位现有安装目录（覆盖升级，保留配置与统计）";
            InstallBtn.Content = $"立即更新至 {AppInfo.Version}";
        }
        else
        {
            ModeBadgeText.Text = $"{AppInfo.Version} 全新安装包";
            PathLabelText.Text = "安装目录";
            InstallBtn.Content = "一键安装";
        }
    }

    private void BrowseDir_Click(object sender, RoutedEventArgs e)
    {
        using var dlg = new FolderBrowserDialog
        {
            Description = "选择无线外设中心的安装 / 更新文件夹",
            UseDescriptionForTitle = true,
            SelectedPath = InstallDirBox.Text
        };
        if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK && !string.IsNullOrWhiteSpace(dlg.SelectedPath))
        {
            string dir = dlg.SelectedPath;
            if (!dir.EndsWith("WirelessGearHub", StringComparison.OrdinalIgnoreCase))
                dir = Path.Combine(dir, "WirelessGearHub");
            InstallDirBox.Text = dir;
        }
    }

    private async void InstallBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_finished) { Close(); return; }
        InstallBtn.IsEnabled = false;
        CancelBtn.IsEnabled = false;

        var opts = new InstallOptions(
            InstallDirBox.Text,
            AutoStartChk.IsChecked == true,
            DesktopShortcutChk.IsChecked == true,
            StartMenuShortcutChk.IsChecked == true,
            LaunchNowChk.IsChecked == true,
            _existing.IsInstalled);

        var outcome = await Task.Run(() => InstallerEngine.Install(opts, msg =>
            Dispatcher.Invoke(() => StatusText.Text = msg)));

        if (outcome.Success)
        {
            _finished = true;
            StatusText.SetResourceReference(TextBlock.ForegroundProperty, "SuccessBrush");
            StatusText.Text = outcome.Message;
            InstallBtn.Content = "完成";
            InstallBtn.IsEnabled = true;
            CancelBtn.Visibility = Visibility.Collapsed;
        }
        else
        {
            StatusText.SetResourceReference(TextBlock.ForegroundProperty, "DangerBrush");
            StatusText.Text = outcome.Message;
            InstallBtn.IsEnabled = true;
            CancelBtn.IsEnabled = true;
        }
    }

    private void CloseBtn_Click(object sender, RoutedEventArgs e) => Close();
}
