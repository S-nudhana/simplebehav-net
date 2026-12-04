using SimpleBehav;
using SimpleBehav.Reporter;

namespace SimpleBehav.Tests;

[NonParallelizable]
public class ArtifactTests
{
    [Test]
    public async Task EmitAsync_LongShardTitles_DoNotCollapseToTheSameDirectory()
    {
        var method = "UserFilledAllPropertyDetailsUpdatesThemProceedToTheNextStepAndValidatePayload";
        var tmp = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        var suite = new[] { "SimpleBehav.Tests", "OneOnboarding", "DetailsPageFeatures" };

        var mobile = await new ArtifactEmitter($"{method}[chromium-mobile {method}]")
            .EmitAsync(new ArtifactEmitter($"{method}[chromium-mobile {method}]").Build("pass"), tmp, suite);
        var desktop = await new ArtifactEmitter($"{method}[chromium-desktop {method}]")
            .EmitAsync(new ArtifactEmitter($"{method}[chromium-desktop {method}]").Build("pass"), tmp, suite);

        Assert.That(mobile, Is.Not.EqualTo(desktop));
        Assert.That(Directory.Exists(mobile));
        Assert.That(Directory.Exists(desktop));
        Directory.Delete(tmp, recursive: true);
    }

    [Test]
    public async Task RebuildAllAsync_RewritesSuiteIndex_FromEveryShardBundle()
    {
        var tmp = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        var suitePath = new[] { "SimpleBehav.Tests", "Booking", "CheckoutTests" };
        var suiteDir = Path.Combine(tmp, Path.Combine(suitePath));

        await WriteShard(tmp, suitePath, "PlaceOrder[chromium-mobile PlaceOrder]", "pass");
        await WriteShard(tmp, suitePath, "PlaceOrder[chromium-desktop PlaceOrder]", "pass");
        // Stale per-shard index that only lists mobile (simulates GitLab last-writer-wins).
        await File.WriteAllTextAsync(Path.Combine(suiteDir, "index.html"),
            "<html><body data-title=\"PlaceOrder[chromium-mobile PlaceOrder]\"></body></html>");

        var rebuilt = await SuiteReporter.RebuildAllAsync(tmp);
        var index = await File.ReadAllTextAsync(Path.Combine(suiteDir, "index.html"));

        Assert.That(rebuilt, Is.EqualTo(1));
        Assert.That(index, Does.Contain("chromium-mobile").And.Contain("chromium-desktop"));
        Directory.Delete(tmp, recursive: true);
    }

    private static async Task WriteShard(string root, string[] suitePath, string title, string status)
    {
        var emitter = new ArtifactEmitter(title);
        emitter.AddStep(new ArtifactStep { Type = StepType.Assert, Label = "ok", DurationMs = 1 });
        await emitter.EmitAsync(emitter.Build(status), root, suitePath);
    }

    [Test]
    public void Build_ReturnsBundle_WithCorrectFields()
    {
        var emitter = new ArtifactEmitter("my scenario");
        emitter.AddStep(new ArtifactStep { Type = StepType.Setup, Label = "preconditions applied", DurationMs = 5 });
        emitter.AddStep(new ArtifactStep { Type = StepType.Act, Label = "interaction complete", DurationMs = 120 });
        emitter.AddStep(new ArtifactStep { Type = StepType.Assert, Label = "toast visible", DurationMs = 300 });

        var bundle = emitter.Build("pass");

        Assert.That(bundle.Title, Is.EqualTo("my scenario"));
        Assert.That(bundle.Status, Is.EqualTo("pass"));
        Assert.That(bundle.Steps.Count, Is.EqualTo(3));
        Assert.That(bundle.Id, Is.Not.Empty);
    }

    [Test]
    public async Task EmitAsync_WritesArtifacts_UnderTestSourcePath()
    {
        var emitter = new ArtifactEmitter("emit test");
        emitter.AddStep(new ArtifactStep { Type = StepType.Assert, Label = "report is visible", DurationMs = 12 });
        var bundle = emitter.Build("pass");
        var tmp = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());

        var dir = await emitter.EmitAsync(bundle, tmp, ["SimpleBehav.Tests", "Booking", "CheckoutTests"]);

        Assert.That(dir, Is.EqualTo(Path.Combine(tmp, "SimpleBehav.Tests", "Booking", "CheckoutTests", "emit-test")));
        Assert.That(File.Exists(Path.Combine(dir, "bundle.json")), Is.True);

        var bundleJson = await File.ReadAllTextAsync(Path.Combine(dir, "bundle.json"));
        Assert.Multiple(() =>
        {
            Assert.That(bundleJson, Does.Contain("\"title\": \"emit test\""));
            Assert.That(bundleJson, Does.Contain("\"type\": \"Assert\""));
        });

        var cucumber = await File.ReadAllTextAsync(Path.Combine(dir, "cucumber.json"));
        Assert.Multiple(() =>
        {
            Assert.That(cucumber, Does.Contain("\"keyword\": \"Then \""));
            Assert.That(cucumber, Does.Contain("\"name\": \"CheckoutTests\""));
            Assert.That(cucumber, Does.Contain("\"status\": \"passed\""));
        });

        Directory.Delete(tmp, recursive: true);
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task EmitAsync_RelativeOutput_PreservesReturnedPathAndRejectsAbsoluteAlias(bool useDotPrefix)
    {
        var relativeRoot = $"reports-{Guid.NewGuid():N}";
        var output = useDotPrefix ? Path.Combine(".", relativeRoot) : relativeRoot;
        var absoluteRoot = Path.GetFullPath(relativeRoot);
        try
        {
            var emitter = new ArtifactEmitter("shared");
            var dir = await emitter.EmitAsync(emitter.Build("fail"), output, ["Checkout"]);

            Assert.That(dir, Is.EqualTo(Path.Combine(output, "Checkout", "shared")));
            Assert.That(Path.IsPathRooted(dir), Is.False);
            var bundlePath = Path.Combine(dir, "bundle.json");
            var originalBundle = await File.ReadAllBytesAsync(bundlePath);
            Assert.That(File.Exists(Path.Combine(dir, "cucumber.json")), Is.True);

            var duplicate = new ArtifactEmitter("shared");
            var error = Assert.ThrowsAsync<InvalidOperationException>(async () =>
                await duplicate.EmitAsync(duplicate.Build("pass"), absoluteRoot, ["Checkout"]));

            Assert.That(error!.Message, Does.Contain(Path.Combine(absoluteRoot, "Checkout", "shared")));
            Assert.That(await File.ReadAllBytesAsync(bundlePath), Is.EqualTo(originalBundle));
        }
        finally
        {
            if (Directory.Exists(absoluteRoot)) Directory.Delete(absoluteRoot, recursive: true);
        }
    }

    [TestCase("Place order", "Place order")]
    [TestCase("Place order!", "Place order?")]
    public async Task EmitAsync_CollidingTitles_RejectsDuplicateAndPreservesFirstArtifacts(
        string originalTitle, string duplicateTitle)
    {
        var tmp = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        try
        {
            var first = new ArtifactEmitter(originalTitle);
            var dir = await first.EmitAsync(first.Build("fail"), tmp, ["CheckoutTests"]);
            var bundlePath = Path.Combine(dir, "bundle.json");
            var cucumberPath = Path.Combine(dir, "cucumber.json");
            var originalBundle = await File.ReadAllTextAsync(bundlePath);
            var originalCucumber = await File.ReadAllTextAsync(cucumberPath);
            var duplicate = new ArtifactEmitter(duplicateTitle);

            var error = Assert.ThrowsAsync<InvalidOperationException>(async () =>
                await duplicate.EmitAsync(duplicate.Build("pass"), tmp, ["CheckoutTests"]));

            Assert.That(error!.Message, Is.EqualTo(
                $"[simplebehav] Scenario name collision: \"{duplicateTitle}\" conflicts with \"{originalTitle}\". " +
                $"Both resolve to artifact path \"{Path.GetFullPath(dir)}\". Use a unique scenario name or variant."));
            Assert.That(await File.ReadAllTextAsync(bundlePath), Is.EqualTo(originalBundle));
            Assert.That(await File.ReadAllTextAsync(cucumberPath), Is.EqualTo(originalCucumber));
        }
        finally
        {
            Directory.Delete(tmp, recursive: true);
        }
    }

    [TestCase("suite")]
    [TestCase("output")]
    public async Task EmitAsync_CaseOnlyPathAliases_RejectsDuplicateAndPreservesFirstArtifacts(string alias)
    {
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        var output = Path.Combine(root, "Artifacts");
        try
        {
            var first = new ArtifactEmitter("Place order");
            var dir = await first.EmitAsync(first.Build("fail"), output, ["Checkout"]);
            var bundlePath = Path.Combine(dir, "bundle.json");
            var cucumberPath = Path.Combine(dir, "cucumber.json");
            var originalBundle = await File.ReadAllBytesAsync(bundlePath);
            var originalCucumber = await File.ReadAllBytesAsync(cucumberPath);
            Assert.That(Directory.GetDirectories(root).Select(Path.GetFileName), Is.EqualTo(new[] { "Artifacts" }));
            Assert.That(Directory.GetDirectories(output).Select(Path.GetFileName), Is.EqualTo(new[] { "Checkout" }));

            var duplicateOutput = alias == "output" ? Path.Combine(root, "artifacts") : output;
            var duplicateSuite = alias == "suite" ? "checkout" : "Checkout";
            var duplicatePath = Path.GetFullPath(Path.Combine(duplicateOutput, duplicateSuite, "place-order"));
            var duplicate = new ArtifactEmitter("Place order");
            var error = Assert.ThrowsAsync<InvalidOperationException>(async () =>
                await duplicate.EmitAsync(duplicate.Build("pass"), duplicateOutput, [duplicateSuite]));

            Assert.That(error!.Message, Is.EqualTo(
                $"[simplebehav] Scenario name collision: \"Place order\" conflicts with \"Place order\". " +
                $"Both resolve to artifact path \"{duplicatePath}\". Use a unique scenario name or variant."));
            Assert.That(await File.ReadAllBytesAsync(bundlePath), Is.EqualTo(originalBundle));
            Assert.That(await File.ReadAllBytesAsync(cucumberPath), Is.EqualTo(originalCucumber));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task EmitAsync_RepeatedEmission_RejectsSameNormalizedPath(bool useRelativeAlias)
    {
        var tmp = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        try
        {
            var emitter = new ArtifactEmitter("Place order");
            var bundle = emitter.Build("pass");
            var dir = await emitter.EmitAsync(bundle, tmp, ["CheckoutTests"]);
            var duplicateRoot = useRelativeAlias
                ? Path.Combine(Path.GetRelativePath(Environment.CurrentDirectory, tmp), ".")
                : tmp;

            var error = Assert.ThrowsAsync<InvalidOperationException>(async () =>
                await emitter.EmitAsync(bundle, duplicateRoot, ["CheckoutTests"]));

            Assert.That(error!.Message, Does.Contain($"artifact path \"{Path.GetFullPath(dir)}\""));
        }
        finally
        {
            Directory.Delete(tmp, recursive: true);
        }
    }

    [Test]
    public async Task EmitAsync_ExistingFilesFromPreviousRun_DoNotClaimPath()
    {
        var tmp = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        var dir = Path.Combine(tmp, "CheckoutTests", "place-order");
        Directory.CreateDirectory(dir);
        try
        {
            await File.WriteAllTextAsync(Path.Combine(dir, "bundle.json"), "previous bundle");
            await File.WriteAllTextAsync(Path.Combine(dir, "cucumber.json"), "previous cucumber");
            var emitter = new ArtifactEmitter("Place order");
            var bundle = emitter.Build("pass");

            var emittedDir = await emitter.EmitAsync(bundle, tmp, ["CheckoutTests"]);

            Assert.That(emittedDir, Is.EqualTo(dir));
            Assert.That(await File.ReadAllTextAsync(Path.Combine(dir, "bundle.json")),
                Does.Contain(bundle.Id).And.Contain("\"title\": \"Place order\""));
            Assert.That(await File.ReadAllTextAsync(Path.Combine(dir, "cucumber.json")),
                Does.Contain(bundle.Id).And.Contain("\"name\": \"Place order\""));
        }
        finally
        {
            Directory.Delete(tmp, recursive: true);
        }
    }

    [Test]
    public async Task EmitAsync_SameTitleInDifferentDirectories_IsAllowed()
    {
        var tmp = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        try
        {
            var emitter = new ArtifactEmitter("Place order");
            var bundle = emitter.Build("pass");
            var first = await emitter.EmitAsync(bundle, tmp, ["CheckoutTests"]);
            var otherSuite = await emitter.EmitAsync(bundle, tmp, ["BookingTests"]);
            var otherRoot = await emitter.EmitAsync(bundle, Path.Combine(tmp, "other-run"), ["CheckoutTests"]);

            Assert.That(new[] { first, otherSuite, otherRoot }, Is.Unique);
            foreach (var dir in new[] { first, otherSuite, otherRoot })
                Assert.That(File.Exists(Path.Combine(dir, "bundle.json")), Is.True);
        }
        finally
        {
            Directory.Delete(tmp, recursive: true);
        }
    }

    [Test]
    public async Task EmitAsync_ConcurrentCollisions_OnlyOneScenarioWritesArtifacts()
    {
        var tmp = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        var start = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        async Task<(string Title, string? Dir, InvalidOperationException? Error)> Emit(string title)
        {
            await start.Task;
            var emitter = new ArtifactEmitter(title);
            try
            {
                var dir = await emitter.EmitAsync(emitter.Build("pass"), tmp, ["CheckoutTests"]);
                return (title, dir, null);
            }
            catch (InvalidOperationException error)
            {
                return (title, null, error);
            }
        }

        try
        {
            var pending = Enumerable.Range(0, 16)
                .Select(index => Emit("Place order" + new string('!', index)))
                .ToArray();
            start.SetResult(true);
            var results = await Task.WhenAll(pending);

            Assert.That(results.Count(result => result.Error is null), Is.EqualTo(1));
            var winner = results.Single(result => result.Error is null);
            foreach (var loser in results.Where(result => result.Error is not null))
            {
                Assert.That(loser.Error!.Message, Is.EqualTo(
                    $"[simplebehav] Scenario name collision: \"{loser.Title}\" conflicts with \"{winner.Title}\". " +
                    $"Both resolve to artifact path \"{Path.GetFullPath(winner.Dir!)}\". Use a unique scenario name or variant."));
            }
            Assert.That(await File.ReadAllTextAsync(Path.Combine(winner.Dir!, "bundle.json")),
                Does.Contain($"\"title\": \"{winner.Title}\""));
            Assert.That(await File.ReadAllTextAsync(Path.Combine(winner.Dir!, "cucumber.json")),
                Does.Contain($"\"name\": \"{winner.Title}\""));
        }
        finally
        {
            if (Directory.Exists(tmp)) Directory.Delete(tmp, recursive: true);
        }
    }

    [TestCase(null)]
    [TestCase("context")]
    [TestCase("trace")]
    [TestCase("action")]
    public async Task Scenario_CollisionRejectsBeforeAnyEffects_EvenAfterFailure(string? firstFailure)
    {
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        var effects = new List<string>();
        var adapter = new RecordingAdapter(effects, firstFailure);

        Task Run(string title, string output) =>
            Spec.FromTestMethod(title, adapter, output, "CheckoutTests.cs")
                .Given(Setup.Create("order ready", () => { }))
                .When<object>("place order", _ =>
                {
                    effects.Add("action");
                    if (firstFailure == "action") throw new InvalidOperationException("action failed");
                })
                .Then("order placed", new RecordingAssertion(effects));

        Dictionary<string, string> Snapshot() => Directory.Exists(root)
            ? Directory.GetFiles(root, "*", SearchOption.AllDirectories)
                .ToDictionary(path => path, path => Convert.ToBase64String(File.ReadAllBytes(path)))
            : new Dictionary<string, string>();

        try
        {
            if (firstFailure is null)
                await Run("Place order!", root);
            else
                Assert.ThrowsAsync<InvalidOperationException>(async () => await Run("Place order!", root));

            Assert.That(effects, Does.Contain("context"));
            if (firstFailure is null)
                Assert.That(effects, Is.EqualTo(new[]
                {
                    "context", "trace start", "setup", "construct", "action", "assertion",
                    "trace stop", "viewer",
                }));
            var originalFiles = Snapshot();
            if (firstFailure is null or "action")
                Assert.That(originalFiles.Keys.Select(Path.GetFileName),
                    Does.Contain("bundle.json").And.Contain("cucumber.json").And.Contain("trace.zip"));
            effects.Clear();

            var alias = Path.Combine(Path.GetRelativePath(Environment.CurrentDirectory, root), ".");
            var error = Assert.ThrowsAsync<InvalidOperationException>(async () =>
                await Run("Place order?", alias));

            Assert.That(error!.Message, Does.StartWith(
                "[simplebehav] Scenario name collision: \"Place order?\" conflicts with \"Place order!\"."));
            Assert.That(effects, Is.Empty);
            Assert.That(Snapshot(), Is.EquivalentTo(originalFiles));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [TestCase("Place order", "Place order")]
    [TestCase("Place order!", "Place order?")]
    public async Task RunScenariosAsync_LateCollisionHasNoEffectsAndDoesNotReserveEarlierEntries(
        string first, string duplicate)
    {
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        var effects = new List<string>();
        var oldConfigure = Spec.ConfigureScenario;
        var oldResolver = Spec.ResolveVariant;
        try
        {
            Spec.Configure(new RecordingAdapter(effects, null), root, "BatchTests");
            Spec.ConfigureScenario = token => { effects.Add("defaults"); return token; };
            Spec.ResolveVariant = null;
            ScenarioDefinition Entry(string title) => new(title, token =>
            {
                effects.Add("build");
                return token.When<object>("place order", _ => effects.Add("action"))
                    .Then("order placed", new RecordingAssertion(effects));
            });

            var error = Assert.ThrowsAsync<InvalidOperationException>(async () =>
                await Spec.RunScenariosAsync([Entry("first"), Entry(first), Entry(duplicate)], "Checkout.cs"));

            Assert.That(error!.Message, Does.Contain($"\"{duplicate}\" conflicts with \"{first}\""));
            Assert.That(effects, Is.Empty);
            Assert.That(Directory.Exists(root), Is.False);
            await Spec.RunScenariosAsync([Entry("first"), Entry(first)], "Checkout.cs");
            Assert.That(effects.Count(effect => effect == "action"), Is.EqualTo(2));
            Assert.That(File.Exists(Path.Combine(root, "BatchTests", "Checkout", "first", "bundle.json")), Is.True);
        }
        finally
        {
            Spec.ConfigureScenario = oldConfigure;
            Spec.ResolveVariant = oldResolver;
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    public async Task RunScenariosAsync_RunsInOrderWithCapturedVariantsAndIndependentPaths()
    {
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        var otherRoot = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        var effects = new List<string>();
        var oldConfigure = Spec.ConfigureScenario;
        var oldResolver = Spec.ResolveVariant;
        var resolverCalls = 0;
        try
        {
            Spec.Configure(new RecordingAdapter(effects, null), root, "BatchTests");
            Spec.ConfigureScenario = token => { effects.Add("defaults"); return token; };
            Spec.ResolveVariant = () => { resolverCalls++; return "mobile"; };
            ScenarioDefinition Entry(string label, string? variant = null) => new("Order", token =>
            {
                effects.Add("build " + label);
                return token.When<object>("place order", _ => effects.Add("action " + label))
                    .Then("order placed", new RecordingAssertion(effects));
            }, variant);

            await Spec.RunScenariosAsync([Entry("one"), Entry("two", "desktop")], "Checkout.cs");
            Assert.That(resolverCalls, Is.EqualTo(1));
            Assert.That(effects.Where(effect => effect.StartsWith("build") || effect.StartsWith("action")),
                Is.EqualTo(new[] { "build one", "action one", "build two", "action two" }));
            Assert.That(await File.ReadAllTextAsync(Path.Combine(root, "BatchTests", "Checkout", "ordermobile", "bundle.json")),
                Does.Contain("\"title\": \"Order[mobile]\""));
            Assert.That(await File.ReadAllTextAsync(Path.Combine(root, "BatchTests", "Checkout", "orderdesktop", "bundle.json")),
                Does.Contain("\"title\": \"Order[desktop]\""));
            await Spec.RunScenariosAsync([Entry("suite")], "Other.cs");
            Spec.Configure(new RecordingAdapter(effects, null), otherRoot, "BatchTests");
            await Spec.RunScenariosAsync([Entry("root")], "Checkout.cs");
            Assert.That(File.Exists(Path.Combine(root, "BatchTests", "Other", "ordermobile", "bundle.json")), Is.True);
            Assert.That(File.Exists(Path.Combine(otherRoot, "BatchTests", "Checkout", "ordermobile", "bundle.json")), Is.True);
        }
        finally
        {
            Spec.ConfigureScenario = oldConfigure;
            Spec.ResolveVariant = oldResolver;
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
            if (Directory.Exists(otherRoot)) Directory.Delete(otherRoot, recursive: true);
        }
    }

    [Test]
    public async Task RunScenariosAsync_StandaloneCollisionPreservesFilesAndLeavesEarlierPathFree()
    {
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        var effects = new List<string>();
        var oldConfigure = Spec.ConfigureScenario;
        var oldResolver = Spec.ResolveVariant;
        try
        {
            Spec.ConfigureScenario = null;
            Spec.ResolveVariant = null;
            var adapter = new RecordingAdapter(effects, null);
            Spec.Configure(adapter, root, "BatchTests");
            await Spec.FromTestMethod("Order!", adapter, root, "Checkout.cs")
                .When<object>("place order", _ => effects.Add("action"))
                .Then("order placed", new RecordingAssertion(effects));
            var files = Directory.GetFiles(root, "*", SearchOption.AllDirectories)
                .ToDictionary(path => path, File.ReadAllBytes);
            effects.Clear();
            ScenarioDefinition Entry(string name) => new(name, token =>
            {
                effects.Add("build");
                return token.When<object>("place order", _ => effects.Add("action"))
                    .Then("order placed", new RecordingAssertion(effects));
            });

            Assert.ThrowsAsync<InvalidOperationException>(async () =>
                await Spec.RunScenariosAsync([Entry("Earlier"), Entry("Order?")], "Checkout.cs"));
            Assert.That(effects, Is.Empty);
            foreach (var file in files)
                Assert.That(File.ReadAllBytes(file.Key), Is.EqualTo(file.Value));
            await Spec.RunScenariosAsync([Entry("Earlier")], "Checkout.cs");
        }
        finally
        {
            Spec.ConfigureScenario = oldConfigure;
            Spec.ResolveVariant = oldResolver;
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    public async Task RunScenariosAsync_ConcurrentBatchesReserveAllOrNothing()
    {
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        var effects = new List<string>();
        var oldConfigure = Spec.ConfigureScenario;
        var oldResolver = Spec.ResolveVariant;
        using var start = new ManualResetEventSlim();
        try
        {
            Spec.Configure(new RecordingAdapter(effects, null), root, "BatchTests");
            Spec.ConfigureScenario = null;
            Spec.ResolveVariant = null;
            ScenarioDefinition Entry(string name) => new(name, token =>
                token.When<object>("place order", _ => { }).Then("order placed", new RecordingAssertion(effects)));
            async Task<bool> Run(string unique)
            {
                start.Wait();
                try
                {
                    await Spec.RunScenariosAsync([Entry(unique), Entry("shared")], "Checkout.cs");
                    return true;
                }
                catch (InvalidOperationException) { return false; }
            }
            var first = Task.Run(() => Run("first"));
            var second = Task.Run(() => Run("second"));
            start.Set();
            var outcomes = await Task.WhenAll(first, second);
            Assert.That(outcomes.Count(value => value), Is.EqualTo(1));
            var loser = outcomes[0] ? "second" : "first";
            await Spec.RunScenariosAsync([Entry(loser)], "Checkout.cs");
            Assert.That(File.Exists(Path.Combine(root, "BatchTests", "Checkout", loser, "bundle.json")), Is.True);
        }
        finally
        {
            Spec.ConfigureScenario = oldConfigure;
            Spec.ResolveVariant = oldResolver;
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    public async Task RunScenariosAsync_ConcurrentStandaloneEmitterSharesAtomicReservation()
    {
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        var effects = new List<string>();
        var oldConfigure = Spec.ConfigureScenario;
        var oldResolver = Spec.ResolveVariant;
        using var start = new ManualResetEventSlim();
        try
        {
            Spec.Configure(new RecordingAdapter(effects, null), root, "BatchTests");
            Spec.ConfigureScenario = null;
            Spec.ResolveVariant = null;
            ScenarioDefinition Entry(string name) => new(name, token =>
                token.When<object>("place order", _ => { }).Then("order placed", new RecordingAssertion(effects)));
            var batch = Task.Run(async () =>
            {
                start.Wait();
                try
                {
                    await Spec.RunScenariosAsync([Entry("unique"), Entry("shared")], "Checkout.cs");
                    return true;
                }
                catch (InvalidOperationException) { return false; }
            });
            var standalone = Task.Run(async () =>
            {
                start.Wait();
                var emitter = new ArtifactEmitter("shared");
                try
                {
                    await emitter.EmitAsync(emitter.Build("pass"), root, ["BatchTests", "Checkout"]);
                    return true;
                }
                catch (InvalidOperationException) { return false; }
            });
            start.Set();
            var outcomes = await Task.WhenAll(batch, standalone);
            Assert.That(outcomes.Count(value => value), Is.EqualTo(1));
            if (!outcomes[0])
                await Spec.RunScenariosAsync([Entry("unique")], "Checkout.cs");
            Assert.That(File.Exists(Path.Combine(root, "BatchTests", "Checkout", "unique", "bundle.json")), Is.True);
        }
        finally
        {
            Spec.ConfigureScenario = oldConfigure;
            Spec.ResolveVariant = oldResolver;
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    public async Task RunScenariosAsync_FailureRetainsReservationsForLaterEntries()
    {
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        var effects = new List<string>();
        var oldConfigure = Spec.ConfigureScenario;
        var oldResolver = Spec.ResolveVariant;
        try
        {
            Spec.Configure(new RecordingAdapter(effects, null), root, "BatchTests");
            Spec.ConfigureScenario = null;
            Spec.ResolveVariant = null;
            ScenarioDefinition Entry(string name, bool fail = false) => new(name, token =>
            {
                effects.Add("build " + name);
                return token.When<object>("place order", _ =>
                    {
                        if (fail) throw new InvalidOperationException("failed");
                    })
                    .Then("order placed", new RecordingAssertion(effects));
            });
            Assert.ThrowsAsync<InvalidOperationException>(async () =>
                await Spec.RunScenariosAsync([Entry("first", true), Entry("later")], "Checkout.cs"));
            Assert.That(effects, Does.Not.Contain("build later"));
            effects.Clear();
            Assert.ThrowsAsync<InvalidOperationException>(async () =>
                await Spec.RunScenariosAsync([Entry("later")], "Checkout.cs"));
            Assert.That(effects, Is.Empty);
        }
        finally
        {
            Spec.ConfigureScenario = oldConfigure;
            Spec.ResolveVariant = oldResolver;
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    public async Task RunScenariosAsync_EmptyInvalidAndRepeatedTokenBehaveSafely()
    {
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        var effects = new List<string>();
        var oldConfigure = Spec.ConfigureScenario;
        var oldResolver = Spec.ResolveVariant;
        ThenToken? retained = null;
        try
        {
            Spec.Configure(new RecordingAdapter(effects, null), root, "BatchTests");
            Spec.ConfigureScenario = token => { effects.Add("defaults"); return token; };
            Spec.ResolveVariant = () => { effects.Add("resolver"); return null; };
            await Spec.RunScenariosAsync([], "Checkout.cs");
            Assert.That(effects, Is.Empty);
            ScenarioDefinition Entry(string name) => new(name, token =>
                retained = token.When<object>("place order", _ => effects.Add("action"))
                    .Then("order placed", new RecordingAssertion(effects)));
            Assert.ThrowsAsync<ArgumentNullException>(async () =>
                await Spec.RunScenariosAsync([Entry("valid"), new ScenarioDefinition("invalid", null!)], "Checkout.cs"));
            Assert.That(effects, Is.Empty);
            await Spec.RunScenariosAsync([Entry("valid")], "Checkout.cs");
            var files = Directory.GetFiles(root, "*", SearchOption.AllDirectories)
                .ToDictionary(path => path, File.ReadAllBytes);
            effects.Clear();
            Assert.ThrowsAsync<InvalidOperationException>(async () => await retained!);
            Assert.That(effects, Is.Empty);
            foreach (var file in files)
                Assert.That(File.ReadAllBytes(file.Key), Is.EqualTo(file.Value));
        }
        finally
        {
            Spec.ConfigureScenario = oldConfigure;
            Spec.ResolveVariant = oldResolver;
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    private sealed class RecordingContext : ISetupContext { }

    private sealed class RecordingAdapter(List<string> effects, string? failure) :
        ISystemUnderTestBuilder, IScenarioTrace
    {
        public Task InitializeAsync() => Task.CompletedTask;
        public Task DisposeAsync() => Task.CompletedTask;

        public ISetupContext CreateContext()
        {
            effects.Add("context");
            if (failure == "context") throw new InvalidOperationException("context failed");
            return new RecordingContext();
        }

        public Task ApplyAsync(ISetupContext context, ISetup setup)
        {
            effects.Add("setup");
            return Task.CompletedTask;
        }

        public T Construct<T>(ISetupContext context) where T : class
        {
            effects.Add("construct");
            return (T)new object();
        }

        public Task StartTraceAsync()
        {
            effects.Add("trace start");
            if (failure == "trace") throw new InvalidOperationException("trace failed");
            return Task.CompletedTask;
        }

        public Task StopTraceAsync(string tracePath)
        {
            effects.Add("trace stop");
            return File.WriteAllTextAsync(tracePath, "first trace");
        }

        public void EnsureViewer(string artifactsRoot) => effects.Add("viewer");
    }

    private sealed class RecordingAssertion(List<string> effects) : IAssertion
    {
        public string Label => "order placed";

        public Task RunAsync(ISetupContext context)
        {
            effects.Add("assertion");
            return Task.CompletedTask;
        }
    }
}
