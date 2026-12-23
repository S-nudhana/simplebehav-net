using System.Reflection;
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

    [Test]
    public async Task RetryAfterPartialFailureDoesNotRegisterSuccessfulScriptsAgain()
    {
        const string scriptA = "window.a = true";
        const string scriptB = "window.b = true";
        var page = DispatchProxy.Create<IPage, ScriptRegistrationPage>();
        var registrations = (ScriptRegistrationPage)(object)page;
        registrations.FailOnceOnScript = scriptB;
        var context = new SetupContext(page);
        context.AddInitScript(scriptA);
        context.AddInitScript(scriptB);

        Assert.ThrowsAsync<InvalidOperationException>(() => context.ApplyAsync());
        Assert.That(registrations.Attempts, Is.EqualTo(new[] { scriptA, scriptB }));
        Assert.That(registrations.RegisteredScripts, Is.EqualTo(new[] { scriptA }));

        await context.ApplyAsync();
        Assert.That(registrations.Attempts, Is.EqualTo(new[] { scriptA, scriptB, scriptB }));
        Assert.That(registrations.RegisteredScripts, Is.EqualTo(new[] { scriptA, scriptB }));

        await context.ApplyAsync();
        Assert.That(registrations.Attempts, Is.EqualTo(new[] { scriptA, scriptB, scriptB }));
    }

    [Test]
    public async Task RetryAfterRouteFailureDoesNotReplayEarlierRegistrations()
    {
        const string script = "window.ready = true";
        var page = DispatchProxy.Create<IPage, ScriptRegistrationPage>();
        var registrations = (ScriptRegistrationPage)(object)page;
        registrations.FailOnceOnRoute = "**/b";
        var context = new SetupContext(page);
        context.AddInitScript(script);
        context.MockRoute("**/a", _ => Task.CompletedTask);
        context.MockRoute("**/b", _ => Task.CompletedTask);

        Assert.ThrowsAsync<InvalidOperationException>(() => context.ApplyAsync());
        Assert.That(registrations.Attempts, Is.EqualTo(new[] { script, "**/a", "**/b" }));

        context.MockRoute("**/c", _ => Task.CompletedTask);
        await context.ApplyAsync();
        await context.ApplyAsync();
        Assert.That(registrations.Attempts, Is.EqualTo(new[] { script, "**/a", "**/b", "**/b", "**/c" }));
    }

    public class ScriptRegistrationPage : DispatchProxy
    {
        public List<string> Attempts { get; } = [];
        public List<string> RegisteredScripts { get; } = [];
        public string? FailOnceOnScript { get; set; }
        public string? FailOnceOnRoute { get; set; }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod?.Name == nameof(IPage.RouteAsync))
            {
                var route = (string)args![0]!;
                Attempts.Add(route);
                if (route == FailOnceOnRoute)
                {
                    FailOnceOnRoute = null;
                    return Task.FromException<IAsyncDisposable>(new InvalidOperationException("Route registration failed."));
                }
                return Task.FromResult<IAsyncDisposable>(null!);
            }
            if (targetMethod?.Name != nameof(IPage.AddInitScriptAsync))
                throw new NotSupportedException(targetMethod?.Name);

            var script = (string)args![0]!;
            Attempts.Add(script);
            if (script == FailOnceOnScript)
            {
                FailOnceOnScript = null;
                return Task.FromException<IAsyncDisposable>(new InvalidOperationException("Script registration failed."));
            }

            RegisteredScripts.Add(script);
            return Task.FromResult<IAsyncDisposable>(null!);
        }
    }

    private sealed class Setup(Action<SetupContext> apply) : IPlaywrightSetup
    {
        public string Label => "browser setup";

        public void Apply(SetupContext context) => apply(context);
    }
}
