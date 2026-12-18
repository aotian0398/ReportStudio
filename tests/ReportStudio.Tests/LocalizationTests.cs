using Xunit;
using ReportStudio.Localization;

namespace ReportStudio.Tests;

public class LocalizationTests
{
    [Theory]
    [InlineData(null, "zh-CN")]
    [InlineData("", "zh-CN")]
    [InlineData("zh-CN", "zh-CN")]
    [InlineData("en-US", "en-US")]
    [InlineData("en", "en-US")]
    [InlineData("en-GB,en;q=0.9,zh-CN;q=0.8", "en-US")]
    [InlineData("zh-CN,zh;q=0.9,en;q=0.8", "zh-CN")]
    [InlineData("fr-FR, en;q=0.5", "en-US")]
    [InlineData("fr-FR", "zh-CN")]
    public void Resolve_language_from_accept_language(string? header, string expected)
    {
        Assert.Equal(expected, Loc.ResolveLanguage(header));
    }

    [Fact]
    public void English_translates_exact_and_interpolated_messages()
    {
        using var scope = Loc.UseLanguage("en-US");
        Assert.Equal("Data source not found", Loc.Translate("数据源不存在"));
        Assert.Equal("Incorrect email or password", Loc.Translate("邮箱或密码不正确"));
        Assert.Equal("Data source not found: ds_weekdata", Loc.Translate("数据源不存在：ds_weekdata"));
        Assert.Equal("Metric “m_rate” is a series metric; use a chart card instead.",
            Loc.Translate("度量值「m_rate」是序列类型，请改用图表卡片。"));
        Assert.Equal("Row 2, “金额” is not a valid number: abc (cleared)",
            Loc.Translate("第 2 行「金额」不是有效数字：abc（已置空）"));
        Assert.Equal("Column “foo” does not exist in data source “ds_devices”.",
            Loc.Translate("数据源「ds_devices」中不存在列「foo」。"));
    }

    [Fact]
    public void Nested_messages_are_translated_recursively()
    {
        using var scope = Loc.UseLanguage("en-US");
        var message = Loc.Translate("数据源「ds_devices」读取失败：数据源「ds_devices」中不存在列「foo」。");
        Assert.Equal("Failed to read data source “ds_devices”: Column “foo” does not exist in data source “ds_devices”.",
            message);
    }

    [Fact]
    public void Untranslated_messages_fall_back_to_chinese_and_zh_is_identity()
    {
        using (Loc.UseLanguage("en-US"))
        {
            Assert.Equal("回溯中文消息", Loc.Translate("回溯中文消息"));
        }
        using (Loc.UseLanguage("zh-CN"))
        {
            Assert.Equal("数据源不存在：ds_weekdata", Loc.Translate("数据源不存在：ds_weekdata"));
        }
    }

    [Fact]
    public void Language_scope_restores_previous_language()
    {
        using (Loc.UseLanguage("en-US"))
        {
            Assert.Equal("en-US", Loc.LanguageCode);
            using (Loc.UseLanguage("zh-CN")) Assert.Equal("zh-CN", Loc.LanguageCode);
            Assert.Equal("en-US", Loc.LanguageCode);
        }
        Assert.Equal("zh-CN", Loc.LanguageCode);
    }
}
