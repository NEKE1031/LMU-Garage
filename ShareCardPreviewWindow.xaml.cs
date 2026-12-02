using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using LMUGarage.Services;
using Microsoft.Win32;

namespace LMUGarage;

public partial class ShareCardPreviewWindow : Window
{
    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    private readonly BitmapSource _bitmap;
    private readonly string _suggestedFileName;

    public ShareCardPreviewWindow(BitmapSource bitmap, string suggestedFileName)
    {
        _bitmap = bitmap;
        _suggestedFileName = suggestedFileName;
        InitializeComponent();

        CardPreviewImage.Source = bitmap;
        TryCopyToClipboard(silent: true);
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        try
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero)
            {
                int useDark = 1;
                DwmSetWindowAttribute(hwnd, 20, ref useDark, sizeof(int));
            }
        }
        catch { }
    }

    private void TryCopyToClipboard(bool silent)
    {
        try
        {
            Clipboard.SetImage(_bitmap);
            StatusHintText.Text = "✅ 已复制到剪贴板！直接去 QQ / 微信 / B站按 Ctrl+V 就能发图";
        }
        catch (Exception ex)
        {
            if (!silent)
                MessageBox.Show($"复制图片失败：{ex.Message}", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
            else
                StatusHintText.Text = "提示：请点击右侧「复制图片」或「另存为 PNG」保存";
        }
    }

    private void CopyImage_Click(object sender, RoutedEventArgs e)
    {
        TryCopyToClipboard(silent: false);
    }

    private void SavePng_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Title = "保存赛车风战绩卡片",
            Filter = "PNG 图片 (*.png)|*.png",
            FileName = _suggestedFileName
        };

        if (dialog.ShowDialog() != true)
            return;

        try
        {
            ShareCardRenderer.SaveBitmapToPng(_bitmap, dialog.FileName);
            StatusHintText.Text = $"💾 已保存到：{dialog.FileName}";
        }
        catch (Exception ex)
        {
            MessageBox.Show($"保存图片失败：{ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
