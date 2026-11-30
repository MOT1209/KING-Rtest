using System.ComponentModel;
using KINGRecorder.Core.Enums;
using KINGRecorder.Presentation.Localization;
using Xunit;

namespace KINGRecorder.Presentation.Tests.Localization;

public class LocalizedStringsTests
{
    [Fact]
    public void EveryKey_HasAnArabicTranslation()
    {
        foreach (var key in LocalizedStrings.Keys)
        {
            Assert.True(LocalizedStrings.HasTranslation(UiLanguage.Arabic, key), $"Missing Arabic text for '{key}'.");
        }
    }

    [Fact]
    public void EveryRecordingState_HasAName()
    {
        var strings = new LocalizedStrings();
        foreach (var state in System.Enum.GetValues<RecordingState>())
        {
            Assert.NotEqual("Status" + state, strings.StateName(state));
        }
    }

    [Fact]
    public void SwitchingToArabic_ChangesTextAndDirection_AndNotifiesAllBindings()
    {
        var strings = new LocalizedStrings();
        string? changed = "unset";
        strings.PropertyChanged += (_, e) => changed = e.PropertyName;

        strings.Language = UiLanguage.Arabic;

        Assert.Equal("ابدأ", strings.Start);
        Assert.True(strings.IsRightToLeft);
        Assert.Equal(string.Empty, changed);
    }

    [Fact]
    public void UnknownKey_FallsBackToTheKey()
    {
        Assert.Equal("NoSuchKey", new LocalizedStrings(UiLanguage.Arabic).Get("NoSuchKey"));
    }
}
