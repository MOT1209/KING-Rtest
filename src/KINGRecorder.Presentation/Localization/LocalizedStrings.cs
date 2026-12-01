using System;
using System.Collections.Generic;
using CommunityToolkit.Mvvm.ComponentModel;
using KINGRecorder.Core.Enums;

namespace KINGRecorder.Presentation.Localization;

/// <summary>The user-interface languages.</summary>
public enum UiLanguage
{
    English,
    Arabic,
}

/// <summary>
/// Every user-visible string, as bindable properties. Switching <see cref="Language"/> raises a change for all
/// properties at once, so x:Bind OneWay bindings refresh without restarting the window.
/// </summary>
public sealed partial class LocalizedStrings : ObservableObject
{
    private static readonly IReadOnlyDictionary<string, string> EnglishTable = new Dictionary<string, string>
    {
        ["AppSubtitle"] = "Professional screen recording studio",
        ["RecordTab"] = "Record",
        ["LibraryTab"] = "Library",
        ["SourceHeader"] = "Source",
        ["ModeFullScreen"] = "Full screen",
        ["ModeWindow"] = "Window",
        ["ModeCustomArea"] = "Custom area",
        ["DisplayLabel"] = "Display",
        ["WindowLabel"] = "Window",
        ["AreaLabel"] = "Area (X, Y, width, height in DIPs)",
        ["RefreshSources"] = "Refresh",
        ["SelectArea"] = "Select area on screen…",
        ["Browse"] = "Browse…",
        ["HideAppFromCapture"] = "Hide KING RECORDER from recordings",
        ["SelectAreaHint"] = "Drag to select the area • Right-click or Esc to cancel",
        ["ShowWindow"] = "Show KING RECORDER",
        ["Exit"] = "Exit",
        ["AudioHeader"] = "Audio",
        ["SystemAudio"] = "System audio",
        ["Microphone"] = "Microphone",
        ["DefaultMicrophone"] = "Default microphone",
        ["VideoHeader"] = "Video",
        ["FrameRateLabel"] = "Frame rate",
        ["QualityLabel"] = "Quality",
        ["QualityLow"] = "Low",
        ["QualityMedium"] = "Medium",
        ["QualityHigh"] = "High",
        ["CaptureCursor"] = "Record mouse cursor",
        ["GpuEncoding"] = "GPU encoding (experimental, without overlays)",
        ["HighlightClicks"] = "Highlight mouse clicks",
        ["CountdownLabel"] = "Countdown",
        ["OutputFolderLabel"] = "Save to",
        ["Start"] = "Start",
        ["Stop"] = "Stop",
        ["Pause"] = "Pause",
        ["Resume"] = "Resume",
        ["Cancel"] = "Cancel",
        ["Screenshot"] = "Screenshot",
        ["LevelsLabel"] = "Levels",
        ["HotkeysHintFormat"] = "{0} start/stop • {1} pause • {2} screenshot",
        ["HotkeysHeader"] = "Shortcuts",
        ["HotkeyRecord"] = "Start / stop",
        ["HotkeyPause"] = "Pause / resume",
        ["HotkeyScreenshot"] = "Screenshot",
        ["Open"] = "Open",
        ["ShowInFolder"] = "Show in folder",
        ["Delete"] = "Delete",
        ["Trim"] = "Trim to new file",
        ["ExportGif"] = "Export GIF",
        ["RangeStart"] = "From (s)",
        ["RangeEnd"] = "To (s)",
        ["EditHint"] = "Trimming copies without re-encoding and starts at the nearest key frame. GIF: 640 px, 10 fps, up to 30 s.",
        ["Refresh"] = "Refresh",
        ["OpenLogs"] = "Open logs folder",
        ["OpenOutputFolder"] = "Open recordings folder",
        ["EmptyLibrary"] = "No recordings yet. Record something and it will appear here.",
        ["LanguageLabel"] = "Language",
        ["StatusIdle"] = "Ready",
        ["StatusInitializing"] = "Starting…",
        ["StatusRecording"] = "Recording",
        ["StatusPaused"] = "Paused",
        ["StatusStopping"] = "Stopping…",
        ["StatusFinalizing"] = "Saving…",
        ["StatusCompleted"] = "Saved",
        ["StatusError"] = "Error",
        ["SavedTo"] = "Saved:",
        ["StartsIn"] = "Starting in",
        ["Webcam"] = "Webcam overlay",
        ["WebcamCamera"] = "Camera",
        ["WebcamCorner"] = "Corner",
        ["WebcamShape"] = "Shape",
        ["WebcamSize"] = "Size",
        ["CornerTopLeft"] = "Top left",
        ["CornerTopRight"] = "Top right",
        ["CornerBottomLeft"] = "Bottom left",
        ["CornerBottomRight"] = "Bottom right",
        ["ShapeRounded"] = "Rounded rectangle",
        ["ShapeCircle"] = "Circle",
    };

    private static readonly IReadOnlyDictionary<string, string> ArabicTable = new Dictionary<string, string>
    {
        ["AppSubtitle"] = "استوديو تسجيل الشاشة الاحترافي",
        ["RecordTab"] = "تسجيل",
        ["LibraryTab"] = "المكتبة",
        ["SourceHeader"] = "المصدر",
        ["ModeFullScreen"] = "الشاشة كاملة",
        ["ModeWindow"] = "نافذة",
        ["ModeCustomArea"] = "منطقة محددة",
        ["DisplayLabel"] = "الشاشة",
        ["WindowLabel"] = "النافذة",
        ["AreaLabel"] = "المنطقة (X، Y، العرض، الارتفاع)",
        ["RefreshSources"] = "تحديث",
        ["SelectArea"] = "تحديد المنطقة على الشاشة…",
        ["Browse"] = "استعراض…",
        ["HideAppFromCapture"] = "إخفاء KING RECORDER من التسجيلات",
        ["SelectAreaHint"] = "اسحب لتحديد المنطقة • زر الفأرة الأيمن أو Esc للإلغاء",
        ["ShowWindow"] = "إظهار KING RECORDER",
        ["Exit"] = "خروج",
        ["AudioHeader"] = "الصوت",
        ["SystemAudio"] = "صوت النظام",
        ["Microphone"] = "الميكروفون",
        ["DefaultMicrophone"] = "الميكروفون الافتراضي",
        ["VideoHeader"] = "الفيديو",
        ["FrameRateLabel"] = "عدد الإطارات",
        ["QualityLabel"] = "الجودة",
        ["QualityLow"] = "منخفضة",
        ["QualityMedium"] = "متوسطة",
        ["QualityHigh"] = "عالية",
        ["CaptureCursor"] = "تسجيل مؤشر الفأرة",
        ["GpuEncoding"] = "الترميز عبر كرت الشاشة (تجريبي، بدون الإضافات المرئية)",
        ["HighlightClicks"] = "إظهار نقرات الفأرة",
        ["CountdownLabel"] = "العد التنازلي",
        ["OutputFolderLabel"] = "الحفظ في",
        ["Start"] = "ابدأ",
        ["Stop"] = "إيقاف",
        ["Pause"] = "إيقاف مؤقت",
        ["Resume"] = "استئناف",
        ["Cancel"] = "إلغاء",
        ["Screenshot"] = "لقطة شاشة",
        ["LevelsLabel"] = "مستوى الصوت",
        ["HotkeysHintFormat"] = "{0} بدء/إيقاف • {1} إيقاف مؤقت • {2} لقطة",
        ["HotkeysHeader"] = "الاختصارات",
        ["HotkeyRecord"] = "بدء / إيقاف",
        ["HotkeyPause"] = "إيقاف مؤقت / استئناف",
        ["HotkeyScreenshot"] = "لقطة شاشة",
        ["Open"] = "فتح",
        ["ShowInFolder"] = "عرض في المجلد",
        ["Delete"] = "حذف",
        ["Trim"] = "قص إلى ملف جديد",
        ["ExportGif"] = "تصدير GIF",
        ["RangeStart"] = "من (ث)",
        ["RangeEnd"] = "إلى (ث)",
        ["EditHint"] = "القص ينسخ بدون إعادة ترميز ويبدأ من أقرب إطار مفتاحي. GIF بعرض 640 و10 إطارات في الثانية وحتى 30 ثانية.",
        ["Refresh"] = "تحديث",
        ["OpenLogs"] = "فتح مجلد السجلات",
        ["OpenOutputFolder"] = "فتح مجلد التسجيلات",
        ["EmptyLibrary"] = "لا توجد تسجيلات بعد. سجّل شيئاً وسيظهر هنا.",
        ["LanguageLabel"] = "اللغة",
        ["StatusIdle"] = "جاهز",
        ["StatusInitializing"] = "جارٍ البدء…",
        ["StatusRecording"] = "يسجّل",
        ["StatusPaused"] = "متوقف مؤقتاً",
        ["StatusStopping"] = "جارٍ الإيقاف…",
        ["StatusFinalizing"] = "جارٍ الحفظ…",
        ["StatusCompleted"] = "تم الحفظ",
        ["StatusError"] = "خطأ",
        ["SavedTo"] = "تم الحفظ:",
        ["StartsIn"] = "يبدأ خلال",
        ["Webcam"] = "الكاميرا فوق التسجيل",
        ["WebcamCamera"] = "الكاميرا",
        ["WebcamCorner"] = "الزاوية",
        ["WebcamShape"] = "الشكل",
        ["WebcamSize"] = "الحجم",
        ["CornerTopLeft"] = "أعلى اليسار",
        ["CornerTopRight"] = "أعلى اليمين",
        ["CornerBottomLeft"] = "أسفل اليسار",
        ["CornerBottomRight"] = "أسفل اليمين",
        ["ShapeRounded"] = "مستطيل بزوايا دائرية",
        ["ShapeCircle"] = "دائرة",
    };

    private UiLanguage _language;

    public LocalizedStrings(UiLanguage language = UiLanguage.English)
    {
        _language = language;
    }

    public UiLanguage Language
    {
        get => _language;
        set
        {
            if (_language == value)
            {
                return;
            }

            _language = value;

            // An empty property name tells bindings that every property changed.
            OnPropertyChanged(string.Empty);
        }
    }

    /// <summary>True for right-to-left languages; the window mirrors its layout.</summary>
    public bool IsRightToLeft => _language == UiLanguage.Arabic;

    /// <summary>Returns the string for <paramref name="key"/> in the current language, falling back to English, then to the key.</summary>
    public string Get(string key)
    {
        var table = _language == UiLanguage.Arabic ? ArabicTable : EnglishTable;
        if (table.TryGetValue(key, out var value))
        {
            return value;
        }

        return EnglishTable.TryGetValue(key, out var english) ? english : key;
    }

    /// <summary>All keys, for completeness checks.</summary>
    public static IEnumerable<string> Keys => EnglishTable.Keys;

    /// <summary>True when <paramref name="key"/> has a translation in <paramref name="language"/>.</summary>
    public static bool HasTranslation(UiLanguage language, string key) =>
        (language == UiLanguage.Arabic ? ArabicTable : EnglishTable).ContainsKey(key);

    /// <summary>The localized name of a recording state.</summary>
    public string StateName(RecordingState state) => Get("Status" + state);

    public string AppSubtitle => Get(nameof(AppSubtitle));

    public string RecordTab => Get(nameof(RecordTab));

    public string LibraryTab => Get(nameof(LibraryTab));

    public string SourceHeader => Get(nameof(SourceHeader));

    public string ModeFullScreen => Get(nameof(ModeFullScreen));

    public string ModeWindow => Get(nameof(ModeWindow));

    public string ModeCustomArea => Get(nameof(ModeCustomArea));

    public string DisplayLabel => Get(nameof(DisplayLabel));

    public string WindowLabel => Get(nameof(WindowLabel));

    public string AreaLabel => Get(nameof(AreaLabel));

    public string RefreshSources => Get(nameof(RefreshSources));

    public string SelectArea => Get(nameof(SelectArea));

    public string Browse => Get(nameof(Browse));

    public string HideAppFromCapture => Get(nameof(HideAppFromCapture));

    public string SelectAreaHint => Get(nameof(SelectAreaHint));

    public string ShowWindow => Get(nameof(ShowWindow));

    public string Exit => Get(nameof(Exit));

    public string AudioHeader => Get(nameof(AudioHeader));

    public string SystemAudio => Get(nameof(SystemAudio));

    public string Microphone => Get(nameof(Microphone));

    public string DefaultMicrophone => Get(nameof(DefaultMicrophone));

    public string VideoHeader => Get(nameof(VideoHeader));

    public string FrameRateLabel => Get(nameof(FrameRateLabel));

    public string QualityLabel => Get(nameof(QualityLabel));

    public string QualityLow => Get(nameof(QualityLow));

    public string QualityMedium => Get(nameof(QualityMedium));

    public string QualityHigh => Get(nameof(QualityHigh));

    public string CaptureCursor => Get(nameof(CaptureCursor));

    public string GpuEncoding => Get(nameof(GpuEncoding));

    public string HighlightClicks => Get(nameof(HighlightClicks));

    public string CountdownLabel => Get(nameof(CountdownLabel));

    public string OutputFolderLabel => Get(nameof(OutputFolderLabel));

    public string Start => Get(nameof(Start));

    public string Stop => Get(nameof(Stop));

    public string Pause => Get(nameof(Pause));

    public string Resume => Get(nameof(Resume));

    public string Cancel => Get(nameof(Cancel));

    public string Screenshot => Get(nameof(Screenshot));

    public string LevelsLabel => Get(nameof(LevelsLabel));

    public string HotkeysHintFormat => Get(nameof(HotkeysHintFormat));

    public string HotkeysHeader => Get(nameof(HotkeysHeader));

    public string HotkeyRecord => Get(nameof(HotkeyRecord));

    public string HotkeyPause => Get(nameof(HotkeyPause));

    public string HotkeyScreenshot => Get(nameof(HotkeyScreenshot));

    public string Open => Get(nameof(Open));

    public string ShowInFolder => Get(nameof(ShowInFolder));

    public string Delete => Get(nameof(Delete));

    public string Trim => Get(nameof(Trim));

    public string ExportGif => Get(nameof(ExportGif));

    public string RangeStart => Get(nameof(RangeStart));

    public string RangeEnd => Get(nameof(RangeEnd));

    public string EditHint => Get(nameof(EditHint));

    public string Refresh => Get(nameof(Refresh));

    public string OpenLogs => Get(nameof(OpenLogs));

    public string OpenOutputFolder => Get(nameof(OpenOutputFolder));

    public string EmptyLibrary => Get(nameof(EmptyLibrary));

    public string LanguageLabel => Get(nameof(LanguageLabel));

    public string StatusIdle => Get(nameof(StatusIdle));

    public string StatusInitializing => Get(nameof(StatusInitializing));

    public string StatusRecording => Get(nameof(StatusRecording));

    public string StatusPaused => Get(nameof(StatusPaused));

    public string StatusStopping => Get(nameof(StatusStopping));

    public string StatusFinalizing => Get(nameof(StatusFinalizing));

    public string StatusCompleted => Get(nameof(StatusCompleted));

    public string StatusError => Get(nameof(StatusError));

    public string SavedTo => Get(nameof(SavedTo));

    public string StartsIn => Get(nameof(StartsIn));

    public string Webcam => Get(nameof(Webcam));

    public string WebcamCamera => Get(nameof(WebcamCamera));

    public string WebcamCorner => Get(nameof(WebcamCorner));

    public string WebcamShape => Get(nameof(WebcamShape));

    public string WebcamSize => Get(nameof(WebcamSize));

    public string CornerTopLeft => Get(nameof(CornerTopLeft));

    public string CornerTopRight => Get(nameof(CornerTopRight));

    public string CornerBottomLeft => Get(nameof(CornerBottomLeft));

    public string CornerBottomRight => Get(nameof(CornerBottomRight));

    public string ShapeRounded => Get(nameof(ShapeRounded));

    public string ShapeCircle => Get(nameof(ShapeCircle));
}
