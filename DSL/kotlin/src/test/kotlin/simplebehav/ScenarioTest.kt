package simplebehav

import java.nio.file.Files
import java.nio.file.Path
import kotlin.reflect.KClass
import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertFailsWith
import kotlin.test.assertSame
import kotlin.test.assertTrue
import kotlinx.coroutines.runBlocking
import kotlinx.serialization.json.Json
import kotlinx.serialization.json.jsonObject
import kotlinx.serialization.json.jsonPrimitive

class ScenarioTest {
    @Test
    fun assertionFailuresKeepTheirIdentityAndWriteReportsAndTraces() = runBlocking {
        for (phase in listOf("given", "when", "then")) {
            val out = Files.createTempDirectory("simplebehav-assertion-$phase")
            val original = assertFailsWith<AssertionError> { assertEquals("expected", "actual") }
            val adapter = FailureRecordingBuilder(if (phase == "given") original else null)
            val runner = ScenarioRunner(out.toString(), listOf("suite"), phase, adapter)
            runner.addSetup(setup("precondition") {})
            runner.setWhen("action") { if (phase == "when") throw original }
            val assertion = object : Assertion {
                override val label = "outcome"
                override suspend fun run(context: SetupContext) {
                    if (phase == "then") throw original
                }
            }

            val failure = assertFailsWith<AssertionError> {
                runner.execute(listOf("outcome" to assertion))
            }

            assertSame(original, failure)
            val scenarioDir = out.resolve("suite/$phase")
            assertTrue(Files.exists(scenarioDir.resolve("bundle.json")), "$phase bundle is missing")
            val bundle = Json.parseToJsonElement(Files.readString(scenarioDir.resolve("bundle.json")))
                .jsonObject
            assertEquals("fail", bundle.getValue("status").jsonPrimitive.content)
            assertTrue(Files.exists(scenarioDir.resolve("cucumber.json")))
            assertTrue(Files.readString(out.resolve("suite/index.html")).contains("1 FAILED"))
            assertTrue(Files.exists(scenarioDir.resolve("trace.zip")), "$phase trace is missing")
            assertTrue(adapter.viewerEnsured)
        }
    }

    @Test
    fun ordinaryExceptionsKeepScenarioContextAndTheOriginalCause() = runBlocking {
        val out = Files.createTempDirectory("simplebehav-exception")
        val original = IllegalArgumentException("invalid input")

        val failure = assertFailsWith<IllegalStateException> {
            failingRunner(out, FailureRecordingBuilder(), original).execute(emptyList())
        }

        assertTrue(failure.message!!.contains("scenario"))
        assertSame(original, failure.cause)
    }

    @Test
    fun jvmErrorsAreNotConvertedIntoScenarioFailures() = runBlocking {
        val out = Files.createTempDirectory("simplebehav-jvm-error")
        val original = LinkageError("broken linkage")

        val failure = assertFailsWith<LinkageError> {
            failingRunner(out, FailureRecordingBuilder(), original).execute(emptyList())
        }

        assertSame(original, failure)
        assertTrue(!Files.exists(out.resolve("suite/scenario/bundle.json")))
    }

    private fun failingRunner(
        out: Path,
        adapter: FailureRecordingBuilder,
        failure: Throwable,
    ) = ScenarioRunner(out.toString(), listOf("suite"), "scenario", adapter).apply {
        setWhen("action") { throw failure }
    }

    @Test
    fun scenarioRecordsGivenWhenThen() = runBlocking {
        val out = Files.createTempDirectory("simplebehav")
        val adapter = RecordingBuilder()
        Spec.configure(adapter, out.toString(), "sample")
        Spec.testName = "AddsItem"
        Spec.testClass = ScenarioTest::class
        Spec.configureScenario = null

        Spec.scenario()
            .given(setup("catalog is stocked") {})
            .When<String>("user adds the item") { adapter.seen = it }
            .then("cart shows the item", object : Assertion {
                override val label = "cart shows the item"
                override suspend fun run(context: SetupContext) {
                    assertEquals("widget", adapter.seen)
                }
            })
            .run()

        assertEquals(listOf("catalog is stocked"), adapter.applied)
        val html = readSuitePage(out)
        assertTrue(html.contains("AddsItem"))
        assertTrue(html.contains("ALL PASSED"))
        assertTrue(html.contains("Given catalog is stocked"))
        assertTrue(html.contains("When user adds the item"))
        assertTrue(html.contains("Then cart shows the item"))
    }

    @Test
    fun failedScenarioStillWritesTheSuitePage() = runBlocking {
        val out = Files.createTempDirectory("simplebehav")
        Spec.configure(RecordingBuilder(), out.toString(), "sample")
        Spec.testName = "RejectsItem"
        Spec.testClass = ScenarioTest::class
        Spec.configureScenario = null

        val failure = kotlin.test.assertFailsWith<IllegalStateException> {
            Spec.scenario()
                .When<String>("user adds the item") { }
                .then("cart shows the item", object : Assertion {
                    override val label = "cart shows the item"
                    override suspend fun run(context: SetupContext) {
                        error("timeout")
                    }
                })
                .run()
        }

        assertTrue(failure.message!!.contains("RejectsItem"))
        val html = readSuitePage(out)
        assertTrue(html.contains("1 FAILED"))
        assertTrue(html.contains("pre-error"))
        assertTrue(html.contains("data-title=\"RejectsItem\" open"))
    }

    @Test
    fun longTitlesDoNotShareADirectory() {
        val method = "UserFilledAllPropertyDetailsUpdatesThemProceedToTheNextStepAndValidatePayload"
        val mobile = ArtifactPaths.slug("$method[chromium-mobile $method]")
        val desktop = ArtifactPaths.slug("$method[chromium-desktop $method]")
        assertTrue(mobile != desktop)
        assertTrue(mobile.length <= 80)
    }

    @Test
    fun duplicateNamesFailBeforeExecutionAndPreserveFailedScenarioArtifacts() = runBlocking {
        for (duplicateTitle in listOf("Order placed", "Order-placed")) {
            val out = Files.createTempDirectory("simplebehav-collision")
            val suite = listOf("suite")
            val first = ScenarioRunner(out.toString(), suite, "Order placed", FailureRecordingBuilder())
            first.setWhen("place order") { throw AssertionError("order rejected") }
            assertFailsWith<AssertionError> { first.execute(emptyList()) }
            val dir = out.resolve("suite/order-placed")
            val original = listOf("bundle.json", "cucumber.json", "trace.zip").associateWith {
                Files.readAllBytes(dir.resolve(it)).toList()
            }
            val originalReport = Files.readString(out.resolve("suite/index.html"))

            val adapter = FailureRecordingBuilder()
            val duplicate = ScenarioRunner(out.resolve(".").toString(), suite, duplicateTitle, adapter)
            duplicate.addSetup(setup("duplicate setup") {})
            duplicate.setWhen("duplicate action") { adapter.effects += "action" }
            val assertion = object : Assertion {
                override val label = "duplicate assertion"
                override suspend fun run(context: SetupContext) {
                    adapter.effects += "assertion"
                }
            }
            val failure = assertFailsWith<IllegalStateException> {
                duplicate.execute(listOf(assertion.label to assertion))
            }

            assertEquals(emptyList(), adapter.effects)

            assertTrue(failure.message!!.contains("Scenario name collision"))
            assertTrue(failure.message!!.contains("\"$duplicateTitle\""))
            assertTrue(failure.message!!.contains("\"Order placed\""))
            assertTrue(failure.message!!.contains(dir.toAbsolutePath().normalize().toString()))
            for ((name, bytes) in original) {
                assertEquals(bytes, Files.readAllBytes(dir.resolve(name)).toList())
            }
            assertEquals(originalReport, Files.readString(out.resolve("suite/index.html")))
        }
    }

    @Test
    fun caseOnlyPathAliasesFailBeforeExecutionAndPreserveArtifacts() = runBlocking {
        for (alias in listOf("suite", "output")) {
            val root = Files.createTempDirectory("simplebehav-case-collision")
            val out = root.resolve("Artifacts")
            val first = ScenarioRunner(out.toString(), listOf("Checkout"), "Order placed", FailureRecordingBuilder())
            first.setWhen("place order") { throw AssertionError("order rejected") }
            assertFailsWith<AssertionError> { first.execute(emptyList()) }
            val dir = out.resolve("Checkout/order-placed")
            val original = listOf("bundle.json", "cucumber.json", "trace.zip").associateWith {
                Files.readAllBytes(dir.resolve(it)).toList()
            }
            val originalReport = Files.readString(out.resolve("Checkout/index.html"))
            assertEquals(listOf("Artifacts"), Files.list(root).use { it.map { path -> path.fileName.toString() }.toList() })
            assertEquals(listOf("Checkout"), Files.list(out).use { it.map { path -> path.fileName.toString() }.toList() })

            val duplicateOut = if (alias == "output") root.resolve("artifacts") else out
            val duplicateSuite = if (alias == "suite") "checkout" else "Checkout"
            val adapter = FailureRecordingBuilder()
            val duplicate = ScenarioRunner(duplicateOut.toString(), listOf(duplicateSuite), "Order placed", adapter)
            val failure = assertFailsWith<IllegalStateException> { duplicate.execute(emptyList()) }
            val duplicatePath = duplicateOut.resolve(duplicateSuite).resolve("order-placed").toAbsolutePath().normalize()
            assertEquals(
                "[simplebehav] Scenario name collision: \"Order placed\" conflicts with \"Order placed\". " +
                    "Both resolve to artifact path \"$duplicatePath\". Use a unique scenario name or variant.",
                failure.message,
            )
            assertEquals(emptyList(), adapter.effects)
            original.forEach { (name, bytes) ->
                assertEquals(bytes, Files.readAllBytes(dir.resolve(name)).toList())
            }
            assertEquals(originalReport, Files.readString(out.resolve("Checkout/index.html")))
        }
    }

    @Test
    fun artifactsLeftByPreviousProcessesDoNotCountAsDuplicateNames() {
        val out = Files.createTempDirectory("simplebehav-previous-run")
        val dir = Files.createDirectories(out.resolve("suite/order-placed"))
        Files.writeString(dir.resolve("bundle.json"), "previous run")
        val emitter = ArtifactEmitter("Order placed")
        val bundle = emitter.build("pass")

        emitter.emit(bundle, emitter.claim(out.toString(), listOf("suite")), listOf("suite"))

        val written = Json.decodeFromString<ArtifactBundle>(Files.readString(dir.resolve("bundle.json")))
        assertEquals(bundle, written)
    }

    @Test
    fun concurrentDuplicateNamesHaveExactlyOneWriter() {
        val out = Files.createTempDirectory("simplebehav-concurrent-collision")
        val executor = java.util.concurrent.Executors.newFixedThreadPool(2)
        val start = java.util.concurrent.CountDownLatch(1)
        try {
            val attempts = listOf("Order placed", "Order-placed").map { title ->
                executor.submit(java.util.concurrent.Callable {
                    start.await()
                    val emitter = ArtifactEmitter(title)
                    runCatching {
                        val dir = emitter.claim(out.toString(), listOf("suite"))
                        emitter.emit(emitter.build("pass"), dir, listOf("suite"))
                    }
                })
            }
            start.countDown()
            val results = attempts.map { it.get(5, java.util.concurrent.TimeUnit.SECONDS) }
            assertEquals(1, results.count { it.isSuccess })
            val failure = results.single { it.isFailure }.exceptionOrNull()
            assertTrue(failure is IllegalStateException)
            assertTrue(failure.message!!.contains("Scenario name collision"))
            val written = Json.decodeFromString<ArtifactBundle>(
                Files.readString(results.single { it.isSuccess }.getOrThrow().resolve("bundle.json")),
            )
            assertTrue(written.title in listOf("Order placed", "Order-placed"))
        } finally {
            executor.shutdownNow()
        }
    }

    @Test
    fun batchesRejectLateDuplicatesWithoutEffectsOrPartialClaims() = runBlocking {
        for (duplicate in listOf("Order placed", "Order-placed")) {
            val out = Files.createTempDirectory("simplebehav-batch-collision")
            val adapter = FailureRecordingBuilder()
            withBatchSpec(out, adapter) {
                val effects = mutableListOf<String>()
                Spec.configureScenario = { effects += "configure"; it }
                fun definition(name: String) = ScenarioDefinition(name) { token ->
                    effects += "build"
                    token.given(setup("setup") {}).When<String>("act") { effects += "act" }
                        .then("assert", assertion { effects += "assert" })
                }
                val failure = assertFailsWith<IllegalStateException> {
                    Spec.runScenarios(listOf(definition("first"), definition("Order placed"), definition(duplicate)))
                }
                assertTrue(failure.message!!.contains("\"$duplicate\""))
                assertTrue(failure.message!!.contains("\"Order placed\""))
                assertTrue(failure.message!!.contains(out.resolve("sample/order-placed").toString()))
                assertEquals(emptyList(), effects)
                assertEquals(emptyList(), adapter.effects)
                assertEquals(0L, Files.list(out).use { it.count() })
                Spec.runScenarios(listOf(definition("first")))
                assertTrue(Files.exists(out.resolve("sample/first/bundle.json")))
            }
        }
    }

    @Test
    fun batchesRunInOrderWithCapturedConfigurationAndVariants() = runBlocking {
        val out = Files.createTempDirectory("simplebehav-batch-order")
        val other = Files.createTempDirectory("simplebehav-batch-other")
        val adapter = FailureRecordingBuilder()
        withBatchSpec(out, adapter) {
            val events = mutableListOf<String>()
            var resolutions = 0
            Spec.resolveVariant = { resolutions++; "default" }
            Spec.configureScenario = { token ->
                events += "configure"
                Spec.configure(FailureRecordingBuilder(), other.toString(), "other")
                Spec.testClass = ScenarioTest::class
                Spec.resolveVariant = { "changed" }
                Spec.configureScenario = null
                token
            }
            fun definition(name: String, variant: String? = null) = ScenarioDefinition(name, variant) { token ->
                events += "build $name $variant"
                token.thenForBatch { events += "run $name $variant" }
            }
            Spec.runScenarios(listOf(definition("one"), definition("two", "mobile"), definition("two", "desktop")))
            assertEquals(1, resolutions)
            assertEquals(listOf(
                "configure", "build one null", "run one null",
                "configure", "build two mobile", "run two mobile",
                "configure", "build two desktop", "run two desktop",
            ), events)
            for ((slug, title) in listOf("onedefault" to "one[default]", "twomobile" to "two[mobile]", "twodesktop" to "two[desktop]")) {
                val bundle = Json.decodeFromString<ArtifactBundle>(Files.readString(out.resolve("sample/$slug/bundle.json")))
                assertEquals(title, bundle.title)
            }
            assertEquals(0L, Files.list(other).use { it.count() })
        }
    }

    @Test
    fun batchRejectsStandaloneCollisionAndPreservesArtifacts() = runBlocking {
        val out = Files.createTempDirectory("simplebehav-batch-standalone")
        val adapter = FailureRecordingBuilder()
        withBatchSpec(out, adapter) {
            Spec.scenario("Order placed").thenForBatch {}.run()
            val dir = out.resolve("sample/order-placed")
            val before = listOf("bundle.json", "cucumber.json", "trace.zip").associateWith {
                Files.readAllBytes(dir.resolve(it)).toList()
            }
            val report = Files.readString(out.resolve("sample/index.html"))
            adapter.effects.clear()
            var built = false
            assertFailsWith<IllegalStateException> {
                Spec.runScenarios(listOf(
                    ScenarioDefinition("unused") { built = true; it.thenForBatch {} },
                    ScenarioDefinition("Order-placed") { built = true; it.thenForBatch {} },
                ))
            }
            assertTrue(!built)
            assertEquals(emptyList(), adapter.effects)
            before.forEach { (name, bytes) -> assertEquals(bytes, Files.readAllBytes(dir.resolve(name)).toList()) }
            assertEquals(report, Files.readString(out.resolve("sample/index.html")))
            Spec.runScenarios(listOf(ScenarioDefinition("unused") { it.thenForBatch {} }))
        }
    }

    @Test
    fun concurrentBatchesReserveAllOrNothing() {
        val out = Files.createTempDirectory("simplebehav-batch-concurrent")
        val executor = java.util.concurrent.Executors.newFixedThreadPool(2)
        try {
            runBlocking {
                withBatchSpec(out, FailureRecordingBuilder()) {
                    val start = java.util.concurrent.CountDownLatch(1)
                    val attempts = listOf("left", "right").map { unique ->
                        executor.submit(java.util.concurrent.Callable {
                            start.await()
                            runCatching {
                                runBlocking {
                                    Spec.runScenarios(listOf(
                                        ScenarioDefinition(unique) { it.thenForBatch {} },
                                        ScenarioDefinition("shared") { it.thenForBatch {} },
                                    ))
                                }
                            }
                        })
                    }
                    start.countDown()
                    val results = attempts.map { it.get(5, java.util.concurrent.TimeUnit.SECONDS) }
                    assertEquals(1, results.count { it.isSuccess })
                    val loser = if (results[0].isFailure) "left" else "right"
                    Spec.runScenarios(listOf(ScenarioDefinition(loser) { it.thenForBatch {} }))
                    assertTrue(Files.exists(out.resolve("sample/$loser/bundle.json")))
                }
            }
        } finally {
            executor.shutdownNow()
        }
    }

    @Test
    fun reservedTokenCannotRunTwiceAndEmptyBatchDoesNothing() = runBlocking {
        val out = Files.createTempDirectory("simplebehav-batch-once")
        val adapter = FailureRecordingBuilder()
        withBatchSpec(out, adapter) {
            var resolves = 0
            Spec.resolveVariant = { resolves++; null }
            var configured = 0
            Spec.configureScenario = { configured++; it }
            Spec.runScenarios(emptyList())
            assertEquals(0, resolves)
            assertEquals(0, configured)
            assertEquals(emptyList(), adapter.effects)
            lateinit var retained: ThenToken
            Spec.runScenarios(listOf(ScenarioDefinition("once") {
                it.thenForBatch {}.also { token -> retained = token }
            }))
            val dir = out.resolve("sample/once")
            val original = Files.readAllBytes(dir.resolve("bundle.json")).toList()
            val effects = adapter.effects.toList()
            assertFailsWith<IllegalStateException> { retained.run() }
            assertEquals(effects, adapter.effects)
            assertEquals(original, Files.readAllBytes(dir.resolve("bundle.json")).toList())
        }
    }

    @Test
    fun batchesUseIndependentSuitesAndOutputRoots() = runBlocking {
        val first = Files.createTempDirectory("simplebehav-batch-root")
        val second = Files.createTempDirectory("simplebehav-batch-root")
        withBatchSpec(first, FailureRecordingBuilder()) {
            val definitions = listOf(ScenarioDefinition("same") { it.thenForBatch {} })
            Spec.runScenarios(definitions)
            Spec.configure(FailureRecordingBuilder(), first.toString(), "another")
            Spec.runScenarios(definitions)
            Spec.configure(FailureRecordingBuilder(), second.toString(), "sample")
            Spec.runScenarios(definitions)
            assertTrue(Files.exists(first.resolve("sample/same/bundle.json")))
            assertTrue(Files.exists(first.resolve("another/same/bundle.json")))
            assertTrue(Files.exists(second.resolve("sample/same/bundle.json")))
        }
    }

    @Test
    fun failedBatchRetainsReservationsForUnexecutedEntries() = runBlocking {
        val out = Files.createTempDirectory("simplebehav-batch-failure")
        val adapter = FailureRecordingBuilder()
        withBatchSpec(out, adapter) {
            var laterBuilt = false
            assertFailsWith<IllegalStateException> {
                Spec.runScenarios(listOf(
                    ScenarioDefinition("first") { token ->
                        token.thenForBatch { error("first failed") }
                    },
                    ScenarioDefinition("later") { token ->
                        laterBuilt = true
                        token.thenForBatch {}
                    },
                ))
            }
            assertTrue(!laterBuilt)
            adapter.effects.clear()
            assertFailsWith<IllegalStateException> {
                Spec.scenario("later").thenForBatch {}.run()
            }
            assertEquals(emptyList(), adapter.effects)
            assertTrue(!Files.exists(out.resolve("sample/later")))
        }
    }

    private suspend fun withBatchSpec(out: Path, adapter: SystemUnderTestBuilder, block: suspend () -> Unit) {
        val previousClass = Spec.testClass
        val previousResolver = Spec.resolveVariant
        val previousConfigure = Spec.configureScenario
        try {
            Spec.configure(adapter, out.toString(), "sample")
            Spec.testClass = null
            Spec.resolveVariant = null
            Spec.configureScenario = null
            block()
        } finally {
            Spec.testClass = previousClass
            Spec.resolveVariant = previousResolver
            Spec.configureScenario = previousConfigure
        }
    }

    private fun GivenToken.thenForBatch(effect: () -> Unit): ThenToken =
        When<String>("action") {}.then("assertion", assertion(effect))

    private fun assertion(effect: () -> Unit) = object : Assertion {
        override val label = "assertion"
        override suspend fun run(context: SetupContext) = effect()
    }
}

private fun readSuitePage(root: java.nio.file.Path): String {
    val index = Files.walk(root).use { paths ->
        paths.filter { it.fileName.toString() == "index.html" }.findFirst().orElseThrow()
    }
    return Files.readString(index)
}

private class RecordingBuilder : SystemUnderTestBuilder {
    val applied = mutableListOf<String>()
    var seen: String? = null
    private val context = object : SetupContext {}

    override suspend fun initialize() = Unit
    override fun createContext(): SetupContext = context
    override suspend fun apply(context: SetupContext, setup: Setup) {
        applied += setup.label
    }

    @Suppress("UNCHECKED_CAST")
    override fun <T : Any> construct(context: SetupContext, type: KClass<T>): T = "widget" as T

    override suspend fun dispose() = Unit
}

private class FailureRecordingBuilder(
    private val setupFailure: Throwable? = null,
) : SystemUnderTestBuilder, ScenarioTrace {
    var viewerEnsured = false
    val effects = mutableListOf<String>()
    private val context = object : SetupContext {}

    override suspend fun initialize() = Unit
    override fun createContext(): SetupContext {
        effects += "context"
        return context
    }
    override suspend fun apply(context: SetupContext, setup: Setup) {
        effects += "setup"
        setupFailure?.let { throw it }
    }

    @Suppress("UNCHECKED_CAST")
    override fun <T : Any> construct(context: SetupContext, type: KClass<T>): T = "widget" as T

    override suspend fun dispose() = Unit
    override suspend fun startTrace() {
        effects += "start trace"
    }
    override suspend fun stopTrace(tracePath: Path) {
        effects += "stop trace"
        Files.writeString(tracePath, "recorded trace")
    }

    override fun ensureViewer(artifactsRoot: Path) {
        effects += "ensure viewer"
        viewerEnsured = true
    }
}
