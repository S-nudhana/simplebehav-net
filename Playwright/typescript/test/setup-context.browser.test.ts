import assert from "node:assert/strict";
import test from "node:test";
import { chromium, type Page } from "playwright";
import { PlaywrightBuilder, PlaywrightSetupContext, type PlaywrightSetup } from "../src/index.ts";

test("repeated setup applications register only newly added scripts and routes", async () => {
  const browser = await chromium.launch({ headless: true });
  const page = await browser.newPage();
  try {
    const builder = new PlaywrightBuilder(page);
    const context = builder.createContext();
    const firstScript = "window.firstSetupCount = (window.firstSetupCount || 0) + 1";
    let firstRouteCount = 0;
    let secondRouteCount = 0;

    await page.route("**/first", (route) =>
      route.fulfill({ contentType: "text/html", body: "first" }),
    );

    const first: PlaywrightSetup = {
      label: "first setup",
      apply(setup) {
        setup.addInitScript(firstScript);
        setup.mockRoute("**/first", (route) => {
          firstRouteCount++;
          return route.fallback();
        });
      },
    };
    const second: PlaywrightSetup = {
      label: "second setup",
      apply(setup) {
        setup.addInitScript("window.secondSetupCount = (window.secondSetupCount || 0) + 1");
        setup.mockRoute("**/second", (route) => {
          secondRouteCount++;
          return route.fulfill({ body: "second" });
        });
      },
    };
    const empty: PlaywrightSetup = { label: "empty setup", apply() {} };

    await builder.apply(context, first);
    await builder.apply(context, second);
    await builder.apply(context, empty);
    await page.goto("https://simplebehav.test/first");
    assert.deepEqual(
      await page.evaluate(() => [Reflect.get(window, "firstSetupCount"), Reflect.get(window, "secondSetupCount")]),
      [1, 1],
    );
    assert.equal(firstRouteCount, 1);
    assert.equal(await page.evaluate(() => fetch("/second").then((response) => response.text())), "second");
    assert.equal(secondRouteCount, 1);

    await builder.apply(context, empty);
    await page.reload();
    assert.deepEqual(
      await page.evaluate(() => [Reflect.get(window, "firstSetupCount"), Reflect.get(window, "secondSetupCount")]),
      [1, 1],
    );
    assert.equal(firstRouteCount, 2);
    assert.equal(await page.evaluate(() => fetch("/second").then((response) => response.text())), "second");
    assert.equal(secondRouteCount, 2);

    await builder.apply(context, {
      label: "repeat first script intentionally",
      apply(setup) { setup.addInitScript(firstScript); },
    } satisfies PlaywrightSetup);
    await page.reload();
    assert.deepEqual(
      await page.evaluate(() => [Reflect.get(window, "firstSetupCount"), Reflect.get(window, "secondSetupCount")]),
      [2, 1],
    );
    assert.equal(firstRouteCount, 3);
  } finally {
    await page.close();
    await browser.close();
  }
});

test("partial failure retries the failed script without registering successful scripts again", async () => {
  const scriptA = "window.a = true";
  const scriptB = "window.b = true";
  const attempts: string[] = [];
  const registeredScripts: string[] = [];
  const failure = new Error("Script registration failed.");
  let failScriptB = true;
  const page = {
    async addInitScript(script: string) {
      attempts.push(script);
      if (script === scriptB && failScriptB) {
        failScriptB = false;
        throw failure;
      }
      registeredScripts.push(script);
    },
  } as Page;
  const context = new PlaywrightSetupContext(page);
  context.addInitScript(scriptA);
  context.addInitScript(scriptB);

  await assert.rejects(context.applyToPage(), (error) => error === failure);
  assert.deepEqual(attempts, [scriptA, scriptB]);
  assert.deepEqual(registeredScripts, [scriptA]);

  await context.applyToPage();
  assert.deepEqual(attempts, [scriptA, scriptB, scriptB]);
  assert.deepEqual(registeredScripts, [scriptA, scriptB]);

  await context.applyToPage();
  assert.deepEqual(attempts, [scriptA, scriptB, scriptB]);
});

test("route registration resumes at the failed route without replaying earlier registrations", async () => {
  const attempts: string[] = [];
  const failure = new Error("Route registration failed.");
  let fail = true;
  const page = {
    async addInitScript(script: string) { attempts.push(script); },
    async route(pattern: string) {
      attempts.push(pattern);
      if (pattern === "**/b" && fail) {
        fail = false;
        throw failure;
      }
    },
  } as Page;
  const context = new PlaywrightSetupContext(page);
  context.addInitScript("window.ready = true");
  context.mockRoute("**/a", () => {});
  context.mockRoute("**/b", () => {});

  await assert.rejects(context.applyToPage(), (error) => error === failure);
  assert.deepEqual(attempts, ["window.ready = true", "**/a", "**/b"]);

  context.mockRoute("**/c", () => {});
  await context.applyToPage();
  await context.applyToPage();
  assert.deepEqual(attempts, ["window.ready = true", "**/a", "**/b", "**/b", "**/c"]);
});
