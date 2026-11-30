using Microsoft.Playwright;
using NUnit.Framework;

namespace SimpleBehav.Tests;

public class PlaywrightSetupContextTests
{
    [Test]
    public async Task InitScriptsAreRegisteredOnceUnlessAddedAgain()
    {
        using var playwright = await Microsoft.Playwright.Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync();
        var page = await browser.NewPageAsync();
        var builder = new PlaywrightBuilder(page);
        var context = builder.CreateContext();
        const string firstScript = "window.firstCount = (window.firstCount || 0) + 1";
        const string secondScript = "window.secondCount = (window.secondCount || 0) + 1";

        await builder.ApplyAsync(context, new Setup(ctx => ctx.AddInitScript(firstScript)));
        await builder.ApplyAsync(context, new Setup(ctx => ctx.AddInitScript(secondScript)));
        await builder.ApplyAsync(context, new Setup(_ => { }));
        await builder.ApplyAsync(context, new Setup(_ => { }));

        await page.GotoAsync("about:blank");
        Assert.That(await page.EvaluateAsync<int>("window.firstCount"), Is.EqualTo(1));
        Assert.That(await page.EvaluateAsync<int>("window.secondCount"), Is.EqualTo(1));

        await builder.ApplyAsync(context, new Setup(ctx => ctx.AddInitScript(firstScript)));
        await page.GotoAsync("about:blank");
        Assert.That(await page.EvaluateAsync<int>("window.firstCount"), Is.EqualTo(2));
        Assert.That(await page.EvaluateAsync<int>("window.secondCount"), Is.EqualTo(1));
    }

    [Test]
    public async Task RoutesAreRegisteredOnceAcrossSetups()
    {
        using var playwright = await Microsoft.Playwright.Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync();
        var page = await browser.NewPageAsync();
        var builder = new PlaywrightBuilder(page);
        var context = builder.CreateContext();
        const string pattern = "**/setup-test";
        var firstCount = 0;
        var secondCount = 0;

        await page.RouteAsync(pattern, route => route.FulfillAsync(new()
        {
            ContentType = "text/html",
            Body = "ok",
        }));
        await builder.ApplyAsync(context, new Setup(ctx => ctx.MockRoute(pattern, route =>
        {
            firstCount++;
            return route.FallbackAsync();
        })));
        await builder.ApplyAsync(context, new Setup(ctx => ctx.MockRoute(pattern, route =>
        {
            secondCount++;
            return route.FallbackAsync();
        })));
        await builder.ApplyAsync(context, new Setup(_ => { }));
        await builder.ApplyAsync(context, new Setup(_ => { }));

        await page.GotoAsync("https://example.com/setup-test");
        Assert.That(firstCount, Is.EqualTo(1));
        Assert.That(secondCount, Is.EqualTo(1));
    }

    private sealed class Setup(Action<SetupContext> apply) : IPlaywrightSetup
    {
        public string Label => "browser setup";

        public void Apply(SetupContext context) => apply(context);
    }
}
