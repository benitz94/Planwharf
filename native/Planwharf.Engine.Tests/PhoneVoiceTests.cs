// Tests for PhoneVoice.cs.
using Xunit;

namespace Planwharf.Engine.Tests;

public class PhoneVoiceTests
{
    [Fact]
    public void NormalizeLanguage_EnAndIt_NormalizesVariants()
    {
        Assert.Equal("en", PhoneVoice.NormalizeLanguage("en"));
        Assert.Equal("en", PhoneVoice.NormalizeLanguage("en-US"));
        Assert.Equal("en", PhoneVoice.NormalizeLanguage("English"));
        Assert.Equal("it", PhoneVoice.NormalizeLanguage("it"));
        Assert.Equal("it", PhoneVoice.NormalizeLanguage("it_IT"));
        Assert.Equal("it", PhoneVoice.NormalizeLanguage("Italiano"));
        Assert.Null(PhoneVoice.NormalizeLanguage("es"));
    }

    [Fact]
    public void Say_SubstitutesVariablesAcrossEnAndItCatalogs()
    {
        var en = PhoneVoice.Say("en", "stopConfirm", new Dictionary<string, string> { ["name"] = "Planwharf" });
        Assert.Contains("Stop the crew for \"Planwharf\"?", en);

        var it = PhoneVoice.Say("it", "stopConfirm", new Dictionary<string, string> { ["name"] = "Planwharf" });
        Assert.Contains("Fermo l'equipaggio di \"Planwharf\"?", it);
    }

    [Fact]
    public void TelegramAlertLabel_MapsStateIconsAcrossLanguages()
    {
        Assert.Equal("Done \u2705", PhoneVoice.TelegramAlertLabel("en", "done"));
        Assert.Equal("Fatto \u2705", PhoneVoice.TelegramAlertLabel("it", "done"));
        Assert.Equal("Failed \u274c", PhoneVoice.TelegramAlertLabel("en", "failed"));
        Assert.Equal("Non riuscito \u274c", PhoneVoice.TelegramAlertLabel("it", "failed"));
    }

    [Theory]
    [InlineData("en", "handover", "Step handed over \ud83c\udfc3", "The work moved to the next step.")]
    [InlineData("it", "handover", "Passaggio di consegne \ud83c\udfc3", "Il lavoro \u00e8 passato al passo successivo.")]
    [InlineData("en", "switched", "Switched model \ud83d\udd01", "The crew changed who is doing this step.")]
    [InlineData("it", "switched", "Modello cambiato \ud83d\udd01", "L'equipaggio ha cambiato chi esegue questo passo.")]
    [InlineData("en", "restarted", "Step restarted \ud83d\udd01", "The same step started again.")]
    [InlineData("it", "restarted", "Passo riavviato \ud83d\udd01", "Lo stesso passo \u00e8 ricominciato.")]
    public void StepTransitions_HaveTheirOwnWordsInBothLanguages(string language, string type, string label, string plain)
    {
        Assert.Equal(label, PhoneVoice.TelegramAlertLabel(language, type));
        Assert.Equal(plain, PhoneVoice.PlainAlert(language, type));
    }

    [Fact]
    public void FitTelegram_ClosesUnclosedTagsAndTruncatesTo4096Characters()
    {
        var shortText = "<b>Hello world</b>";
        Assert.Equal(shortText, PhoneVoice.FitTelegram(shortText));

        var longHtml = "<b>" + new string('a', 4100) + "</b>";
        var fitted = PhoneVoice.FitTelegram(longHtml);
        Assert.True(fitted.Length <= 4096);
        Assert.EndsWith("</b>\n…", fitted);
    }
}
