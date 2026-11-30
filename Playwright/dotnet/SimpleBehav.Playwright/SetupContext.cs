using Microsoft.Playwright;

namespace SimpleBehav;

/// <summary>
/// Playwright-specific setup context. Used by PlaywrightAdapter to accumulate
/// route handlers and init scripts before applying them to IPage.
/// </summary>
public sealed class SetupContext : ISetupContext
{
    private readonly IPage _page;
    private readonly Queue<(string Pattern, Func<IRoute, Task> Handler)> _routeHandlers = new();
    private readonly Queue<string> _initScripts = new();

    public SetupContext(IPage page) => _page = page;

    public IPage Page => _page;

    public void MockRoute(string pattern, Func<IRoute, Task> handler) =>
        _routeHandlers.Enqueue((pattern, handler));

    public void AddInitScript(string script) =>
        _initScripts.Enqueue(script);

    public async Task ApplyAsync()
    {
        while (_initScripts.Count > 0)
        {
            await _page.AddInitScriptAsync(_initScripts.Peek());
            _initScripts.Dequeue();
        }

        while (_routeHandlers.Count > 0)
        {
            var (pattern, handler) = _routeHandlers.Peek();
            await _page.RouteAsync(pattern, route => handler(route));
            _routeHandlers.Dequeue();
        }
    }
}
