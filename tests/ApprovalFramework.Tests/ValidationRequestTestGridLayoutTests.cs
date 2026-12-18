using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SIT.DepartmentSystem.Web.Components.Shared;
using SIT.DepartmentSystem.Web.Models.Api;

namespace ApprovalFramework.Tests;

public sealed class ValidationRequestTestGridLayoutTests
{
    private static readonly string[] Codes = ["FIRST", "SECOND", "THIRD", "FOURTH"];

    [Theory]
    [InlineData("SmallCell", "RADIO")]
    [InlineData("WiFi", "PERFORMANCE")]
    public async Task SelectedItemsKeepTheirOwnParametersInOneFullWidthRow(string productCode, string categoryCode)
    {
        var cases = new[]
        {
            new[] { "FIRST" },
            new[] { "SECOND" },
            new[] { "FIRST", "SECOND" },
            new[] { "FIRST", "THIRD" },
            new[] { "SECOND", "THIRD" } // FIRST was unchecked after a later item was selected.
        };

        foreach (var selected in cases)
        {
            var html = await RenderAsync(productCode, categoryCode, selected);
            var starts = Regex.Matches(html, "<div class=\"validation-test-entry(?<selected> with-parameters)?\\s*\"[^>]*data-test-item-code=\"(?<code>[^\"]+)\"[^>]*>");
            Assert.Equal(Codes, starts.Select(match => match.Groups["code"].Value));

            for (var index = 0; index < starts.Count; index++)
            {
                var code = starts[index].Groups["code"].Value;
                var end = index + 1 < starts.Count ? starts[index + 1].Index : html.Length;
                var row = html[starts[index].Index..end];
                var isSelected = selected.Contains(code);

                Assert.Equal(isSelected, starts[index].Groups["selected"].Success);
                Assert.Matches($"<strong[^>]*>{code}</strong>", row);
                Assert.Equal(isSelected, row.Contains($"data-parameter-code=\"{code}_PARAM_1\"", StringComparison.Ordinal));
                Assert.Equal(isSelected, row.Contains($"data-parameter-code=\"{code}_PARAM_2\"", StringComparison.Ordinal));
                foreach (var other in Codes.Where(other => other != code))
                    Assert.DoesNotContain($"data-parameter-code=\"{other}_PARAM_", row);
            }
        }
    }

    [Fact]
    public void GridKeepsTwoColumnsAndSelectedItemsSpanBothWithTheirOwnTwoColumnContent()
    {
        var css = File.ReadAllText(Path.Combine(RepositoryRoot(), "Components", "Shared", "ValidationRequestPreview.razor.css"));
        Assert.Contains(".validation-test-grid{display:grid;grid-template-columns:repeat(2,minmax(0,1fr))", css);
        Assert.Contains(".validation-test-entry.with-parameters{grid-column:1/-1;display:grid;grid-template-columns:repeat(2,minmax(0,1fr))", css);
        Assert.Contains("@media(max-width:760px){.validation-test-entry.with-parameters{grid-template-columns:1fr}}", css);
    }

    private static async Task<string> RenderAsync(string productCode, string categoryCode, string[] selected)
    {
        var categoryId = Guid.NewGuid();
        var items = Codes.Select((code, index) => new ValidationTestItemDto(
            Guid.NewGuid(), categoryId, code, code, null, null, false, true, false, index,
            [new ValidationParameterDto(Guid.NewGuid(), null, $"{code}_PARAM_1", $"{code} parameter 1",
                null, null, "Text", false, true, 1, null, [], []),
             new ValidationParameterDto(Guid.NewGuid(), null, $"{code}_PARAM_2", $"{code} parameter 2",
                null, null, "Text", false, true, 2, null, [], [])])).ToList();
        var category = new ValidationTestCategoryDto(categoryId, categoryCode, categoryCode, true, true, 1, items);
        var preview = new ValidationRequestPreviewDto("TEST", Guid.NewGuid(), 1, productCode, productCode, [], [category]);

        var services = new ServiceCollection();
        services.AddLogging();
        await using var provider = services.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
        return await renderer.Dispatcher.InvokeAsync(async () =>
            (await renderer.RenderComponentAsync<ValidationRequestPreview>(ParameterView.FromDictionary(
                new Dictionary<string, object?>
                {
                    [nameof(ValidationRequestPreview.Preview)] = preview,
                    [nameof(ValidationRequestPreview.SelectedTestItemCodes)] = new HashSet<string>(selected)
                }))).ToHtmlString());
    }

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "SIT.DepartmentSystem.Web.csproj")))
                return directory.FullName;
            directory = directory.Parent;
        }
        throw new DirectoryNotFoundException();
    }
}
