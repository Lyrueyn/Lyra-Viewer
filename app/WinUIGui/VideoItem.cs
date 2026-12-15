using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace WinUIGui;

// B站首页视频卡片的数据模型
public class VideoItem : System.ComponentModel.INotifyPropertyChanged
{
    private static readonly SolidColorBrush GoldBadgeBg = new(Windows.UI.Color.FromArgb(0xD8, 0x3E, 0x26, 0x0A));
    private static readonly SolidColorBrush GoldBadgeFg = new(Windows.UI.Color.FromArgb(0xFF, 0xFF, 0xE2, 0x8A));
    private static readonly SolidColorBrush CyanBadgeBg = new(Windows.UI.Color.FromArgb(0xD4, 0x0E, 0x2A, 0x52));
    private static readonly SolidColorBrush CyanBadgeFg = new(Windows.UI.Color.FromArgb(0xFF, 0x86, 0xFA, 0xFF));
    private static readonly SolidColorBrush SoftBadgeBg = new(Windows.UI.Color.FromArgb(0xCC, 0x22, 0x1A, 0x4E));
    private static readonly SolidColorBrush SoftBadgeFg = new(Windows.UI.Color.FromArgb(0xFF, 0xDF, 0xD2, 0xFF));

    public string Title { get; set; } = "";
    public string Author { get; set; } = "";
    public string Plays { get; set; } = "";
    public string Danmaku { get; set; } = "";
    public string Duration { get; set; } = "";
    public int DurationMs { get; set; }
    public string FilePath { get; set; } = "";
    public int Id { get; set; }
    public string Bvid { get; set; } = "";
    public int Page { get; set; } = 0;
    public string OrderKey { get; set; } = "";
    public string Quality { get; set; } = "";
    public string Source { get; set; } = "bilibili";
    public string Desc { get; set; } = "";
    public int VersionCount { get; set; } = 1;
    public bool HasSubtitle { get; set; }
    public ImageSource? Cover { get; set; }
    public Visibility PlaceholderVisibility => Cover == null ? Visibility.Visible : Visibility.Collapsed;
    public string ThumbText { get; set; } = "";
    public Brush ThumbBrush { get; set; } = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 42, 42, 42));

    public string AuthorInitial
    {
        get
        {
            if (string.IsNullOrWhiteSpace(Author)) return "璃";
            foreach (char ch in Author.Trim())
                if (!char.IsWhiteSpace(ch)) return ch.ToString().ToUpperInvariant();
            return "璃";
        }
    }

    public string SourceLabel => Source switch
    {
        "youtube" => "YouTube",
        "local" => "本地",
        _ => "B站",
    };

    public bool IsHighQuality
    {
        get
        {
            string q = (Quality ?? "") + " " + (Title ?? "");
            return q.Contains("4K", StringComparison.OrdinalIgnoreCase)
                || q.Contains("8K", StringComparison.OrdinalIgnoreCase)
                || q.Contains("HDR", StringComparison.OrdinalIgnoreCase)
                || q.Contains("杜比", StringComparison.OrdinalIgnoreCase)
                || q.Contains("Dolby", StringComparison.OrdinalIgnoreCase)
                || q.Contains("FLAC", StringComparison.OrdinalIgnoreCase)
                || q.Contains("无损", StringComparison.OrdinalIgnoreCase)
                || q.Contains("Hi-Res", StringComparison.OrdinalIgnoreCase);
        }
    }

    public string QualityBadge
    {
        get
        {
            string q = Quality ?? "";
            if (q.Contains("杜比", StringComparison.OrdinalIgnoreCase) || q.Contains("Dolby", StringComparison.OrdinalIgnoreCase) || Title.Contains("杜比", StringComparison.OrdinalIgnoreCase)) return "DOLBY · HDR";
            if (q.Contains("8K", StringComparison.OrdinalIgnoreCase)) return "8K UHD";
            if (q.Contains("HDR", StringComparison.OrdinalIgnoreCase) || Title.Contains("4KHDR", StringComparison.OrdinalIgnoreCase)) return "4K · HDR";
            if (q.Contains("4K", StringComparison.OrdinalIgnoreCase)) return "4K UHD";
            if (q.Contains("1080P60", StringComparison.OrdinalIgnoreCase)) return "1080P60";
            if (q.Contains("1080P+", StringComparison.OrdinalIgnoreCase) || q.Contains("高码率", StringComparison.OrdinalIgnoreCase)) return "1080P+";
            if (q.Contains("1080", StringComparison.OrdinalIgnoreCase)) return "1080P";
            if (Title.Contains("flac", StringComparison.OrdinalIgnoreCase) || Title.Contains("无损", StringComparison.OrdinalIgnoreCase)) return "HI-RES · FLAC";
            if (Source == "local") return "本地典藏";
            return string.IsNullOrWhiteSpace(q) ? "" : q;
        }
    }

    public Visibility QualityVis => string.IsNullOrEmpty(QualityBadge) ? Visibility.Collapsed : Visibility.Visible;
    public Brush QualityBadgeBg => IsHighQuality ? GoldBadgeBg : (QualityBadge.Contains("1080") ? CyanBadgeBg : SoftBadgeBg);
    public Brush QualityBadgeFg => IsHighQuality ? GoldBadgeFg : (QualityBadge.Contains("1080") ? CyanBadgeFg : SoftBadgeFg);
    public Visibility SubtitleBadgeVis => HasSubtitle ? Visibility.Visible : Visibility.Collapsed;

    // ★ 断点续播进度光条（卡片宽 272）
    public bool HasResume => _resumeVis == Visibility.Visible;
    public long ResumePosMs { get; private set; }
    private double _resumeBarWidth;
    public double ResumeBarWidth
    {
        get => _resumeBarWidth;
        private set { if (Math.Abs(_resumeBarWidth - value) > 0.5) { _resumeBarWidth = value; OnPC(nameof(ResumeBarWidth)); } }
    }
    private string _resumeBadgeText = "";
    public string ResumeBadgeText
    {
        get => _resumeBadgeText;
        private set { if (_resumeBadgeText != value) { _resumeBadgeText = value; OnPC(nameof(ResumeBadgeText)); } }
    }
    private Visibility _resumeVis = Visibility.Collapsed;
    public Visibility ResumeVis
    {
        get => _resumeVis;
        private set { if (_resumeVis != value) { _resumeVis = value; OnPC(nameof(ResumeVis)); } }
    }

    public void ApplyResume(long posMs, long durMs)
    {
        if (posMs >= 5000 && durMs > 0 && posMs < durMs - 5000)
        {
            ResumePosMs = posMs;
            double frac = Math.Clamp((double)posMs / durMs, 0.03, 1.0);
            ResumeBarWidth = Math.Round(272.0 * frac);
            long s = posMs / 1000;
            ResumeBadgeText = $"续播 {s / 60:D2}:{s % 60:D2}";
            ResumeVis = Visibility.Visible;
        }
        else
        {
            ResumePosMs = 0;
            ResumeBarWidth = 0;
            ResumeBadgeText = "";
            ResumeVis = Visibility.Collapsed;
        }
    }

    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
    private void OnPC(string name) => PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(name));
}
