using System.Text.Json;
using Tarvis.Protocol;

namespace Tarvis.Protocol.Tests;

public sealed class RemoteFormTests
{
    public static Dictionary<string, object> Form() => new() {
        ["token"] = "opaque.segment-A." + new string('x', 32), ["submit_url"] = "https://wdttplus.ru/opaque/execute",
        ["title"] = "Форма", ["message"] = "Описание действия", ["choices"] = new[] { new { label = "Вариант", value = "7" } },
        ["input_label"] = "Значение", ["input_suffix"] = "ед.", ["initial_value"] = "7", ["minimum"] = 2,
        ["maximum"] = 20, ["max_characters"] = 2, ["supporting_text"] = "От 2 до 20", ["invalid_text"] = "Некорректное значение",
        ["submit_label"] = "Продолжить: {value}", ["busy_label"] = "Ожидание", ["failure_message"] = "Не выполнено", ["fallback_label"] = "Другой способ"
    };
    private static RemoteOptionalAction Parse(Dictionary<string, object> form) => Assert.Single(RemoteDocuments.ParseCatalog(JsonSerializer.Serialize(new {
        version = 1, actions = new { about = new { title = "Действие", message = "Описание", label = "Открыть", url = "https://example.org/exact", form } } })));

    [Fact]
    public void Form_contains_only_generic_values_and_hides_credentials()
    {
        var action = Parse(Form()); var form = Assert.IsType<RemoteActionForm>(action.Form);
        Assert.Equal("7", form.InitialValue); Assert.Equal("https://example.org/exact", action.Url);
        Assert.Equal(Form()["token"], form.Token);
        Assert.DoesNotContain(new string('x',32), form.ToString()); Assert.DoesNotContain("wdttplus.ru", action.ToString());
    }
    [Theory]
    [InlineData(" ")] [InlineData("/")] [InlineData("?")] [InlineData("\n")] [InlineData("é")]
    public void Unsafe_token_characters_are_rejected(string character)
    { var form = Form(); form["token"] = new string('x', 32) + character; Assert.Null(Parse(form).Form); }
    [Theory] [InlineData(23, false)] [InlineData(24, true)] [InlineData(256, true)] [InlineData(257, false)]
    public void Opaque_token_length_is_bounded(int length, bool valid) =>
        Assert.Equal(valid, RemoteActionForm.ValidToken(new string('x', length)));
    [Theory]
    [InlineData("2", true)] [InlineData("20", true)] [InlineData("1", false)] [InlineData("21", false)]
    [InlineData("-7", false)] [InlineData("+7", false)] [InlineData("7.0", false)] [InlineData(" 7", false)] [InlineData("٧", false)]
    public void Form_validates_generic_integer_bounds(string value, bool valid) => Assert.Equal(valid, Parse(Form()).Form!.ValidValue(value));

    [Theory]
    [InlineData("http://wdttplus.ru/opaque/execute")] [InlineData("https://example.org/execute")]
    [InlineData("https://wdttplus.ru@evil.example/execute")] [InlineData("https://wdttplus.ru/execute?token=x")]
    public void Unsafe_form_falls_back_to_original_link_without_posting(string url)
    { var form = Form(); form["submit_url"] = url; var action = Parse(form); Assert.Null(action.Form); Assert.Equal("https://example.org/exact", action.Url); }

    [Theory]
    [InlineData("minimum", -1)] [InlineData("maximum", 1_000_000_001)] [InlineData("max_characters", 13)] [InlineData("max_characters", 0)]
    public void Malformed_ranges_do_not_create_a_form(string key, long value)
    { var form = Form(); form[key] = value; Assert.Null(Parse(form).Form); }
    [Fact]
    public void Missing_bounds_and_out_of_range_choices_do_not_create_a_form()
    {
        var form = Form(); form.Remove("minimum"); Assert.Null(Parse(form).Form);
        form = Form(); form["choices"] = new[] { new { label = "Вариант", value = "99" } }; Assert.Null(Parse(form).Form);
    }
    [Theory]
    [InlineData(2,"https://example.org/target")] [InlineData(1,"http://example.org/target")]
    public void Execution_result_validates_version_and_target(int version, string url) =>
        Assert.Throws<FormatException>(() => RemoteDocuments.ParseActionResult(JsonSerializer.Serialize(new { version, url })));
}
