package simplebehav.playwright

import com.microsoft.playwright.Playwright
import com.microsoft.playwright.Route
import kotlinx.coroutines.runBlocking
import org.junit.jupiter.api.Assertions.assertEquals
import org.junit.jupiter.api.Tag
import org.junit.jupiter.api.Test

@Tag("browser")
class PlaywrightSetupContextTest {
    private fun setup(action: (PlaywrightSetupContext) -> Unit) = object : PlaywrightSetup {
        override val label = "setup"
        override fun apply(context: PlaywrightSetupContext) = action(context)
    }

    @Test
    fun `each init script runs once after multiple setups`() = runBlocking {
        Playwright.create().use { playwright ->
            playwright.chromium().launch().use { browser ->
                val page = browser.newPage()
                val builder = PlaywrightBuilder(page)
                val context = builder.createContext()
                builder.apply(context, setup { it.addInitScript("window.firstCount = (window.firstCount || 0) + 1") })
                builder.apply(context, setup { it.addInitScript("window.secondCount = (window.secondCount || 0) + 1") })

                page.navigate("data:text/html,<html></html>")
                assertEquals(1, (page.evaluate("window.firstCount") as Number).toInt())
                assertEquals(1, (page.evaluate("window.secondCount") as Number).toInt())
            }
        }
    }

    @Test
    fun `each route is registered once after multiple setups`() = runBlocking {
        Playwright.create().use { playwright ->
            playwright.chromium().launch().use { browser ->
                val page = browser.newPage()
                page.route("**/first") { it.fulfill(Route.FulfillOptions().setBody("first")) }
                var firstCalls = 0
                var secondCalls = 0
                val builder = PlaywrightBuilder(page)
                val context = builder.createContext()
                builder.apply(context, setup { context ->
                    context.mockRoute("**/first") { route ->
                        firstCalls++
                        route.fallback()
                    }
                })
                builder.apply(context, setup { context ->
                    context.mockRoute("**/second") { route ->
                        secondCalls++
                        route.fulfill(Route.FulfillOptions().setBody("second"))
                    }
                })

                page.navigate("https://example.test/first")
                page.navigate("https://example.test/second")
                assertEquals(1, firstCalls)
                assertEquals(1, secondCalls)
            }
        }
    }
}
