using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace WinPlus
{
    /// <summary>The "Video editor" page: FFmpeg, and the way into the editor window (pick or drop a video).</summary>
    internal sealed class VideoEditPage : StackPanel
    {
        private static Style St(string key) => (Style)Application.Current.FindResource(key);

        public VideoEditPage()
        {
            AllowDrop = true;
            DragOver += (_, e) =>
            {
                e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
                e.Handled = true;
            };
            Drop += (_, e) =>
            {
                if (e.Data.GetData(DataFormats.FileDrop) is not string[] files) return;
                var video = files.FirstOrDefault(f => VideoEditorWindow.VideoExt.Contains(Path.GetExtension(f).ToLowerInvariant()));
                if (video != null) VideoEditorWindow.ShowWindow(Window.GetWindow(this), video);
            };

            Children.Add(VideoPage.ToolRow(
                "FFmpeg", Lang.T("يحتاجه عشان يفتح المقطع ويحفظه (تقريبًا 140 ميقا)"),
                () => Converter.FindFfmpeg() != null, (p, c) => Converter.DownloadFfmpegAsync(p, c)));

            var open = new Button { Style = St("AccentButton"), Content = Lang.T("افتح المعدّل"), Padding = new Thickness(18, 7, 18, 7) };
            open.Click += (_, _) => VideoEditorWindow.ShowWindow(Window.GetWindow(this));
            Children.Add(VideoPage.Row(open, "", Lang.T("معدّل المقاطع"), Lang.T("افتحه واختر مقطع، أو اسحب المقطع على هالصفحة"), 3));

            Children.Add(VideoPage.Card(Lang.T("قص"), Lang.T("حرّك المقبضين في الشريط وخذ الجزء اللي تبيه بس.")));
            Children.Add(VideoPage.Card(Lang.T("الصوت"), Lang.T("شيل صوت المقطع أو علّه وخفّضه، وأضف أغنية أو صوت فوقه وحدد من وين يبدأ.")));
            Children.Add(VideoPage.Card(Lang.T("صور وكتابة"), Lang.T("حط صور وكتابة فوق المقطع، اختر الخط والحجم واللون، وحركهم بالماوس.")));
            Children.Add(VideoPage.Card(Lang.T("احجب جزء"), Lang.T("غبّش أو بكسل أو غطِّ بالأسود أي مكان في المقطع، مثل وجه أو رقم لوحة.")));
            Children.Add(VideoPage.Card(Lang.T("متى يطلع"), Lang.T("كل شي تضيفه تقدر تحدد من أي ثانية يبدأ وإلى متى.")));
        }
    }
}
