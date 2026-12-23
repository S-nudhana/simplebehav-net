package simplebehav.playwright

import com.microsoft.playwright.Page
import java.lang.reflect.Proxy
import org.junit.jupiter.api.Assertions.assertEquals
import org.junit.jupiter.api.Assertions.assertSame
import org.junit.jupiter.api.Assertions.assertThrows
import org.junit.jupiter.api.Test

class PlaywrightSetupContextRetryTest {
    @Test
    fun retriesFailedScriptWithoutRegisteringSuccessfulScriptsAgain() {
        val scriptA = "window.a = true"
        val scriptB = "window.b = true"
        val attempts = mutableListOf<String>()
        val registeredScripts = mutableListOf<String>()
        val failure = IllegalStateException("Script registration failed.")
        var failScriptB = true
        val page = Proxy.newProxyInstance(Page::class.java.classLoader, arrayOf(Page::class.java)) { _, method, args ->
            if (method.name != "addInitScript") throw UnsupportedOperationException(method.name)
            val script = args!![0] as String
            attempts += script
            if (script == scriptB && failScriptB) {
                failScriptB = false
                throw failure
            }
            registeredScripts += script
            null
        } as Page
        val context = PlaywrightSetupContext(page)
        context.addInitScript(scriptA)
        context.addInitScript(scriptB)

        assertSame(failure, assertThrows(IllegalStateException::class.java) { context.applyToPage() })
        assertEquals(listOf(scriptA, scriptB), attempts)
        assertEquals(listOf(scriptA), registeredScripts)

        context.applyToPage()
        assertEquals(listOf(scriptA, scriptB, scriptB), attempts)
        assertEquals(listOf(scriptA, scriptB), registeredScripts)

        context.applyToPage()
        assertEquals(listOf(scriptA, scriptB, scriptB), attempts)
    }

    @Test
    fun retriesFailedRouteWithoutReplayingEarlierRegistrations() {
        val script = "window.ready = true"
        val attempts = mutableListOf<String>()
        val failure = IllegalStateException("Route registration failed.")
        var fail = true
        val page = Proxy.newProxyInstance(Page::class.java.classLoader, arrayOf(Page::class.java)) { _, method, args ->
            if (method.name != "route" && method.name != "addInitScript") throw UnsupportedOperationException(method.name)
            val entry = args!![0] as String
            attempts += entry
            if (entry == "**/b" && fail) {
                fail = false
                throw failure
            }
            null
        } as Page
        val context = PlaywrightSetupContext(page)
        context.addInitScript(script)
        context.mockRoute("**/a") {}
        context.mockRoute("**/b") {}

        assertSame(failure, assertThrows(IllegalStateException::class.java) { context.applyToPage() })
        assertEquals(listOf(script, "**/a", "**/b"), attempts)

        context.mockRoute("**/c") {}
        context.applyToPage()
        context.applyToPage()
        assertEquals(listOf(script, "**/a", "**/b", "**/b", "**/c"), attempts)
    }
}
