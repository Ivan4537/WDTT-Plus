using System.Text;

namespace Tarvis.Core.Tests;

public sealed class PresentationTextTests
{
    [Fact]
    public void NewAndPreviouslyFlattenedNumberedInstructionsHaveSeparateSteps()
    {
        string[] expected = ["1. Откройте документ.", "2. Выберите файл.", "3. Подтвердите действие."];
        Assert.Equal(expected, PresentationText.Blocks(string.Join("\r\n\r\n", expected), numbered: true));
        Assert.Equal(expected, PresentationText.Blocks(string.Concat(expected), numbered: true));
        Assert.Single(PresentationText.Blocks(string.Concat(expected)));
    }

    [Fact]
    public void OrdinaryParagraphsAndIpv4AddressesAreNotTreatedAsSteps()
    {
        Assert.Equal(new[] { "Введение", "Описание" }, PresentationText.Blocks("Введение\n\nОписание"));
        Assert.Single(PresentationText.Blocks("Адрес 1.1.1.1. Следующее предложение.", numbered: true));
    }

    [Fact]
    public void DisplayRedactionKeepsLineBreaksButStillRemovesSecretsAndUrls()
    {
        const string secret = "line-one\r\nline-two";
        var clean = new Redactor([secret]);
        string value = clean.CleanPresentation("Введение\r\n\r\n" + secret + "\nhttps://example.org/?token=private-value\nКонец\0");
        Assert.Contains("Введение\n\n", value); Assert.Contains("\nКонец", value);
        Assert.DoesNotContain("line-one", value); Assert.DoesNotContain("line-two", value);
        Assert.DoesNotContain("private-value", value); Assert.DoesNotContain('\0', value);
        Assert.DoesNotContain('\n', clean.Clean("Обычный\nжурнал"));
    }

    [Fact]
    public void DisplayRedactionRejectsProtocolAndEncodedSecretsBeforeFormatting()
    {
        const string secret = "display-test-secret"; var clean = new Redactor([secret]);
        Assert.Equal("[protected protocol event]", clean.CleanPresentation("Заголовок\nSTART_CONFIG|opaque"));
        Assert.DoesNotContain(secret, clean.CleanPresentation(secret));
        Assert.DoesNotContain(Convert.ToBase64String(Encoding.UTF8.GetBytes(secret)), clean.CleanPresentation(Convert.ToBase64String(Encoding.UTF8.GetBytes(secret))));
        Assert.Equal(2400, clean.CleanPresentation(new string('x', 2500)).Length);
        Assert.Equal(800, clean.Clean(new string('x', 2500)).Length);
    }
}
