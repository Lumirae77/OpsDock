using OpsDock.App.Services;

namespace OpsDock.App.Tests;

public sealed class ConsumerLocaleTests
{
    [Fact]
    public void EverySharedUiResourceHasFiveTranslations()
    {
        Assert.Equal(7, ConsumerLocale.Languages.Length);
        Assert.True(ConsumerLocale.TranslatedKeys.Count >= 130);
        foreach (var label in ConsumerAppearance.EnglishResourceText)
            Assert.True(ConsumerLocale.HasTranslation(label), $"Missing translation: {label}");
    }

    [Theory]
    [InlineData("es", "Compartir pantalla")]
    [InlineData("de", "Bildschirm teilen")]
    [InlineData("fr", "Partager l’écran")]
    [InlineData("pt-BR", "Compartilhar tela")]
    [InlineData("zh-CN", "共享屏幕")]
    public void CommonActionUsesSelectedLanguage(string language, string expected)
    {
        Assert.Equal(expected, ConsumerLocale.Translate(language, "Показать экран", "Share screen"));
        Assert.NotEmpty(ConsumerLocale.CultureFor(language).Name);
        var status = ConsumerLocale.Translate(language, "", "Sharing · frame {0} · {1} · Ctrl+Shift+F10 to stop");
        Assert.Contains("TEST_TITLE", string.Format(ConsumerLocale.CultureFor(language), status, 1, "TEST_TITLE"));
    }

    [Fact]
    public void LegacyLanguagePreferenceRemainsCompatible()
    {
        Assert.Equal("ru", ConsumerLocale.Normalize("xx"));
        Assert.Equal("pt-BR", ConsumerLocale.Normalize("pt-br"));
        Assert.Equal("en", ConsumerLocale.Normalize("en"));
    }
}