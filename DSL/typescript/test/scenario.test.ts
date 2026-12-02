import assert from "node:assert/strict";
import { mkdir, mkdtemp, readdir, writeFile } from "node:fs/promises";
import { tmpdir } from "node:os";
import path from "node:path";
import test from "node:test";
import { readFile } from "node:fs/promises";
import {
  type Assertion,
  type Constructable,
  type SetupContext,
  type SystemUnderTestBuilder,
  Spec,
  setup,
  slug,
} from "../src/index.ts";
import { generateSuitePage } from "../src/suiteReport.ts";

class Widget {
  readonly name = "widget";
}

test("scenario records Given When Then and writes bundle.json", async () => {
  const out = await mkdtemp(path.join(tmpdir(), "simplebehav-"));
  const adapter = new RecordingBuilder();
  Spec.configure(adapter, out, "sample");
  Spec.testName = "AddsItem";
  Spec.suite = ["sample", "Scenario"];
  Spec.configureScenario = undefined;

  await Spec.scenario()
    .given(setup("catalog is stocked"))
    .when("user adds the item", Widget, (widget) => {
      adapter.seen = widget.name;
    })
    .then("cart shows the item", {
      label: "cart shows the item",
      async run() {
        assert.equal(adapter.seen, "widget");
      },
    } satisfies Assertion)
    .run();

  assert.deepEqual(adapter.applied, ["catalog is stocked"]);
  const bundles = await findBundles(out);
  assert.equal(bundles.length, 1);
  const pages = await findNamed(out, "index.html");
  assert.equal(pages.length, 1);
  const html = await readFile(pages[0], "utf8");
  assert.match(html, /AddsItem/);
  assert.match(html, /ALL PASSED/);
  assert.match(html, /Given catalog is stocked/);
  assert.match(html, /When user adds the item/);
  assert.match(html, /Then cart shows the item/);
});

test("a failed scenario still writes the suite page", async () => {
  const out = await mkdtemp(path.join(tmpdir(), "simplebehav-"));
  Spec.configure(new RecordingBuilder(), out, "sample");
  Spec.testName = "RejectsItem";
  Spec.suite = ["sample", "Scenario"];
  Spec.configureScenario = undefined;

  await assert.rejects(
    () => Spec.scenario()
      .when("user adds the item", Widget, () => undefined)
      .then("cart shows the item", {
        label: "cart shows the item",
        async run() {
          throw new Error("timeout");
        },
      } satisfies Assertion)
      .run(),
    /RejectsItem/,
  );

  const pages = await findNamed(out, "index.html");
  const html = await readFile(pages[0], "utf8");
  assert.match(html, /1 FAILED/);
  assert.match(html, /pre-error/);
  assert.match(html, /data-title="RejectsItem" open/);
});

test("suite page lists scenarios and points at the trace viewer", () => {
  const html = generateSuitePage("CheckoutTests", [
    {
      slug: "user-places-order",
      bundle: {
        id: "1",
        title: "user places order",
        status: "pass",
        startedAt: "2026-11-09T00:00:00.000Z",
        durationMs: 1234,
        steps: [
          { type: "Setup", label: "checkout page is available", durationMs: 4 },
          { type: "Assert", label: "toast visible", durationMs: 300 },
        ],
      },
    },
    {
      slug: "user-clears-card",
      bundle: {
        id: "2",
        title: "user clears card",
        status: "fail",
        startedAt: "2026-11-09T00:00:01.000Z",
        durationMs: 40,
        steps: [{ type: "Assert", label: "FAILED: timeout", durationMs: 40, error: "timeout" }],
      },
    },
  ], "../../trace-viewer/index.html");

  assert.match(html, /CheckoutTests/);
  assert.match(html, /Given checkout page is available/);
  assert.match(html, /1 FAILED/);
  assert.match(html, /"\.\.\/\.\.\/trace-viewer\/index\.html"/);
  assert.match(html, /data-title="user clears card" open/);
  assert.equal(html.includes("data:image/png;base64"), false);
});

test("long titles do not share a directory", () => {
  const method = "UserFilledAllPropertyDetailsUpdatesThemProceedToTheNextStepAndValidatePayload";
  const mobile = slug(`${method}[chromium-mobile ${method}]`);
  const desktop = slug(`${method}[chromium-desktop ${method}]`);
  assert.notEqual(mobile, desktop);
  assert.ok(mobile.length <= 80);
});

for (const [firstTitle, duplicateTitle] of [
  ["AddsItem", "AddsItem"],
  ["AddsItem!", "AddsItem?"],
]) {
  test(`artifact collision rejects "${duplicateTitle}" after "${firstTitle}" without overwriting artifacts`, async () => {
    const out = await mkdtemp(path.join(tmpdir(), "simplebehav-"));
    Spec.configure(new RecordingBuilder(), out, "sample");
    Spec.suite = ["sample", "Scenario"];
    Spec.configureScenario = undefined;
    Spec.resolveVariant = undefined;

    await recordedScenario(firstTitle, "first action").run();
    const dir = path.join(out, "sample", "Scenario", slug(firstTitle));
    const files = [
      path.join(dir, "bundle.json"),
      path.join(dir, "cucumber.json"),
      path.join(path.dirname(dir), "index.html"),
      path.join(dir, "trace.zip"),
    ];
    await writeFile(files[3], "first trace");
    const originalArtifacts = await Promise.all(files.map((file) => readFile(file)));

    const duplicateBuilder = new CollisionRecordingBuilder();
    Spec.configure(duplicateBuilder, out, "sample");
    const duplicate = Spec.scenario(duplicateTitle)
      .given(setup("duplicate setup"))
      .when("duplicate action", Widget, () => {
        duplicateBuilder.calls.push("action");
      })
      .then("duplicate assertion", {
        label: "duplicate assertion",
        async run() {
          duplicateBuilder.calls.push("assertion");
        },
      });
    await assert.rejects(duplicate.run(), {
      message: `[simplebehav] Scenario name collision: "${duplicateTitle}" conflicts with "${firstTitle}". Both resolve to artifact path "${path.resolve(dir)}". Use a unique scenario name or variant.`,
    });

    assert.deepEqual(duplicateBuilder.calls, []);
    assert.deepEqual(await Promise.all(files.map((file) => readFile(file))), originalArtifacts);
    assert.deepEqual(await findBundles(out), [path.join(dir, "bundle.json")]);
  });
}

for (const failure of ["context", "action"]) {
  test(`a first scenario failing during ${failure} retains its artifact claim`, async () => {
    const out = await mkdtemp(path.join(tmpdir(), "simplebehav-"));
    const firstBuilder = new CollisionRecordingBuilder();
    firstBuilder.failContext = failure === "context";
    Spec.configure(firstBuilder, out, "sample");
    Spec.suite = ["sample", "Scenario"];
    Spec.configureScenario = undefined;
    Spec.resolveVariant = undefined;
    await assert.rejects(
      Spec.scenario("AddsItem!")
        .when("first action", Widget, () => {
          throw new Error("first failure");
        })
        .then("first assertion", {
          label: "first assertion",
          async run() {},
        })
        .run(),
      /first failure/,
    );
    const files = [
      ...await findNamed(out, "bundle.json"),
      ...await findNamed(out, "cucumber.json"),
      ...await findNamed(out, "index.html"),
    ];
    const originalArtifacts = await Promise.all(files.map((file) => readFile(file)));
    const duplicateBuilder = new CollisionRecordingBuilder();
    Spec.configure(duplicateBuilder, out, "sample");

    await assert.rejects(recordedScenario("AddsItem?", "duplicate action").run(), {
      message: `[simplebehav] Scenario name collision: "AddsItem?" conflicts with "AddsItem!". Both resolve to artifact path "${path.resolve(out, "sample", "Scenario", "addsitem")}". Use a unique scenario name or variant.`,
    });

    assert.deepEqual(duplicateBuilder.calls, []);
    assert.deepEqual(await Promise.all(files.map((file) => readFile(file))), originalArtifacts);
    assert.equal((await findBundles(out)).length, failure === "context" ? 0 : 1);
  });
}

test("artifact collision detects normalized absolute directory aliases", async () => {
  const out = await mkdtemp(path.join(tmpdir(), "simplebehav-"));
  Spec.configure(new RecordingBuilder(), out, "sample");
  Spec.suite = ["sample", "Scenario"];
  Spec.configureScenario = undefined;
  Spec.resolveVariant = undefined;
  await recordedScenario("AddsItem", "first action").run();

  Spec.configure(new RecordingBuilder(), path.relative(process.cwd(), out), "sample");
  Spec.suite = ["sample", ".", "Scenario"];
  await assert.rejects(recordedScenario("AddsItem", "duplicate action").run(), {
    message: `[simplebehav] Scenario name collision: "AddsItem" conflicts with "AddsItem". Both resolve to artifact path "${path.resolve(out, "sample", "Scenario", "addsitem")}". Use a unique scenario name or variant.`,
  });
});

test("existing artifacts from a previous process do not claim the scenario path", async () => {
  const out = await mkdtemp(path.join(tmpdir(), "simplebehav-"));
  const dir = path.join(out, "sample", "Scenario", "addsitem");
  await mkdir(dir, { recursive: true });
  await writeFile(path.join(dir, "bundle.json"), JSON.stringify({ title: "previous run" }));
  await writeFile(path.join(dir, "cucumber.json"), "previous cucumber report");
  Spec.configure(new RecordingBuilder(), out, "sample");
  Spec.suite = ["sample", "Scenario"];
  Spec.configureScenario = undefined;
  Spec.resolveVariant = undefined;

  await recordedScenario("AddsItem", "current action").run();

  const bundle = JSON.parse(await readFile(path.join(dir, "bundle.json"), "utf8"));
  assert.equal(bundle.title, "AddsItem");
  assert.equal(bundle.status, "pass");
  assert.equal(bundle.steps[0].label, "current action");
  assert.match(await readFile(path.join(dir, "cucumber.json"), "utf8"), /current action/);
});

test("concurrent artifact claims allow only the first scenario to write", async () => {
  const out = await mkdtemp(path.join(tmpdir(), "simplebehav-"));
  Spec.configure(new RecordingBuilder(), out, "sample");
  Spec.suite = ["sample", "Scenario"];
  Spec.configureScenario = undefined;
  Spec.resolveVariant = undefined;
  const first = recordedScenario("AddsItem!", "first action");
  const duplicate = recordedScenario("AddsItem?", "duplicate action");

  const results = await Promise.allSettled([first.run(), duplicate.run()]);

  assert.equal(results[0].status, "fulfilled");
  assert.equal(results[1].status, "rejected");
  const dir = path.join(out, "sample", "Scenario", "addsitem");
  if (results[1].status === "rejected") {
    assert.equal(
      results[1].reason.message,
      `[simplebehav] Scenario name collision: "AddsItem?" conflicts with "AddsItem!". Both resolve to artifact path "${path.resolve(dir)}". Use a unique scenario name or variant.`,
    );
  }
  const bundle = JSON.parse(await readFile(path.join(dir, "bundle.json"), "utf8"));
  assert.equal(bundle.title, "AddsItem!");
  assert.equal(bundle.steps[0].label, "first action");
  const cucumberReport = await readFile(path.join(dir, "cucumber.json"), "utf8");
  assert.match(cucumberReport, /first action/);
  assert.doesNotMatch(cucumberReport, /duplicate action/);
});

test("running the same scenario token twice rejects the second emission", async () => {
  const out = await mkdtemp(path.join(tmpdir(), "simplebehav-"));
  Spec.configure(new RecordingBuilder(), out, "sample");
  Spec.suite = ["sample", "Scenario"];
  Spec.configureScenario = undefined;
  Spec.resolveVariant = undefined;
  const scenario = recordedScenario("AddsItem", "first action");
  await scenario.run();
  const file = path.join(out, "sample", "Scenario", "addsitem", "bundle.json");
  const originalBundle = await readFile(file);

  await assert.rejects(scenario.run(), /Scenario name collision/);

  assert.deepEqual(await readFile(file), originalBundle);
});

function recordedScenario(name: string, label: string) {
  let observed: string | undefined;
  return Spec.scenario(name)
    .when(label, Widget, (widget) => {
      observed = widget.name;
    })
    .then("the widget was used", {
      label: "the widget was used",
      async run() {
        assert.equal(observed, "widget");
      },
    });
}

async function findBundles(root: string): Promise<string[]> {
  return findNamed(root, "bundle.json");
}

async function findNamed(root: string, name: string): Promise<string[]> {
  const found: string[] = [];
  async function walk(dir: string): Promise<void> {
    for (const entry of await readdir(dir, { withFileTypes: true })) {
      const full = path.join(dir, entry.name);
      if (entry.isDirectory()) await walk(full);
      else if (entry.name === name) found.push(full);
    }
  }
  await walk(root);
  return found;
}

class RecordingBuilder implements SystemUnderTestBuilder {
  readonly applied: string[] = [];
  seen: string | undefined;
  private readonly context: SetupContext = {};

  async initialize(): Promise<void> {}
  createContext(): SetupContext {
    return this.context;
  }
  async apply(_context: SetupContext, item: { label: string }): Promise<void> {
    this.applied.push(item.label);
  }
  construct<T>(_context: SetupContext, type: Constructable<T>): T {
    return new type();
  }
  async dispose(): Promise<void> {}
}

class CollisionRecordingBuilder extends RecordingBuilder {
  readonly calls: string[] = [];
  failContext = false;

  override createContext(): SetupContext {
    this.calls.push("context");
    if (this.failContext) throw new Error("first failure");
    return super.createContext();
  }

  override async apply(context: SetupContext, item: { label: string }): Promise<void> {
    this.calls.push("setup");
    await super.apply(context, item);
  }

  override construct<T>(context: SetupContext, type: Constructable<T>): T {
    this.calls.push("construct");
    return super.construct(context, type);
  }

  async startTrace(): Promise<void> {
    this.calls.push("startTrace");
  }

  async stopTrace(): Promise<void> {
    this.calls.push("stopTrace");
  }

  async ensureViewer(): Promise<void> {
    this.calls.push("ensureViewer");
  }
}
