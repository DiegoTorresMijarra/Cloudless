package app.devicecloud.android

import android.content.pm.ApplicationInfo
import android.os.ParcelFileDescriptor
import android.security.keystore.KeyGenParameterSpec
import android.security.keystore.KeyProperties
import androidx.test.ext.junit.runners.AndroidJUnit4
import androidx.test.platform.app.InstrumentationRegistry
import app.devicecloud.backup.bridge.OpenIdProbe
import java.security.KeyPairGenerator
import java.security.KeyStore
import javax.net.ssl.KeyManagerFactory
import javax.net.ssl.SSLContext
import kotlinx.coroutines.runBlocking
import okhttp3.mockwebserver.MockResponse
import okhttp3.mockwebserver.MockWebServer
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test
import org.junit.runner.RunWith

/** The guarantees of app-android.md §14 that the system gives, whatever its WebView is. */
@RunWith(AndroidJUnit4::class)
class SystemTest {
    private val instrumentation = InstrumentationRegistry.getInstrumentation()

    @Test
    fun nothingOfTheAppCanBeBackedUp() {
        val application = instrumentation.targetContext.applicationInfo

        assertEquals(0, application.flags and ApplicationInfo.FLAG_ALLOW_BACKUP)
        shellCommand("bmgr enable true")
        val name = instrumentation.targetContext.packageName
        val output = shellCommand("bmgr backupnow $name")
        // The line of the package: the run as a whole ends with `Success` even so.
        assertTrue(output, output.contains("Package $name with result: Backup is not allowed"))
    }

    @Test
    fun aServerWithACertificateOfAnUnknownAuthorityFails() =
        probe(selfSignedContext()) { responds, requests -> assertEquals(false to 0, responds to requests) }

    /** The same server with a certificate of an authority the build trusts is accepted. */
    @Test
    fun aServerWithACertificateOfATrustedAuthorityAnswers() =
        probe(trustedContext()) { responds, requests -> assertEquals(true to 1, responds to requests) }

    private fun probe(context: SSLContext, verify: (responds: Boolean, requests: Int) -> Unit) {
        val server = MockWebServer()
        server.useHttps(context.socketFactory, false)
        server.enqueue(MockResponse().setBody("""{"issuer":"x"}"""))
        server.start()

        try {
            val responds = runBlocking { OpenIdProbe(5_000).responds("https://localhost:${server.port}") }
            verify(responds, server.requestCount)
        } finally {
            server.shutdown()
        }
    }

    /** The certificate of `localhost` that the build signs with the test authority of `debug-overrides`. */
    private fun trustedContext(): SSLContext {
        val password = "changeit".toCharArray()
        val store = KeyStore.getInstance("PKCS12")
        instrumentation.context.assets.open("devicecloud_test_leaf.p12").use { store.load(it, password) }
        return serverContext(store, password)
    }

    private fun serverContext(store: KeyStore, password: CharArray?): SSLContext {
        val keys = KeyManagerFactory.getInstance(KeyManagerFactory.getDefaultAlgorithm())
            .apply { init(store, password) }
        return SSLContext.getInstance("TLS").apply { init(keys.keyManagers, null, null) }
    }

    private fun shellCommand(command: String): String =
        ParcelFileDescriptor.AutoCloseInputStream(instrumentation.uiAutomation.executeShellCommand(command))
            .use { it.readBytes().decodeToString() }

    /** A key generated in the Android Keystore comes with a self-signed certificate. */
    private fun selfSignedContext(): SSLContext {
        KeyPairGenerator.getInstance(KeyProperties.KEY_ALGORITHM_EC, "AndroidKeyStore").apply {
            initialize(
                KeyGenParameterSpec.Builder(ALIAS, KeyProperties.PURPOSE_SIGN)
                    .setDigests(
                        KeyProperties.DIGEST_NONE,
                        KeyProperties.DIGEST_SHA256,
                        KeyProperties.DIGEST_SHA384,
                        KeyProperties.DIGEST_SHA512,
                    )
                    .build(),
            )
            generateKeyPair()
        }
        return serverContext(KeyStore.getInstance("AndroidKeyStore").apply { load(null) }, null)
    }

    private companion object {
        const val ALIAS = "shell-test-untrusted"
    }
}
