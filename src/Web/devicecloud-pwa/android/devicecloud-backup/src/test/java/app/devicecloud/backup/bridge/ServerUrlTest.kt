package app.devicecloud.backup.bridge

import org.junit.Assert.assertEquals
import org.junit.Test

class ServerUrlTest {
    private fun origins(allowLoopbackHttp: Boolean, vararg raw: String) =
        raw.associateWith { ServerUrl.parse(it, allowLoopbackHttp)?.origin }

    @Test
    fun acceptsHttpsAndNormalisesTheOrigin() = assertEquals(
        mapOf(
            "https://nas.local:8443" to "https://nas.local:8443",
            "https://nas.local:8443/" to "https://nas.local:8443",
            "HTTPS://NAS.Local" to "https://nas.local",
            "https://nas.local:443" to "https://nas.local",
            "https://192.168.1.10:8443" to "https://192.168.1.10:8443",
            "https://nas.tail1234.ts.net" to "https://nas.tail1234.ts.net",
            "https://bücher.example" to "https://xn--bcher-kva.example",
            // Cyrillic «а»: the dialog must show what will really be resolved.
            "https://pаypal.example" to "https://xn--pypal-4ve.example",
        ),
        origins(
            false,
            "https://nas.local:8443",
            "https://nas.local:8443/",
            "HTTPS://NAS.Local",
            "https://nas.local:443",
            "https://192.168.1.10:8443",
            "https://nas.tail1234.ts.net",
            "https://bücher.example",
            "https://pаypal.example",
        ),
    )

    @Test
    fun rejectsEverythingElse() {
        val raw = arrayOf(
            "",
            " ",
            "nas.local",
            "http://nas.local",
            "http://localhost:8080",
            "ftp://nas.local",
            "https://",
            "https://user@nas.local",
            "https://user:pw@nas.local",
            "https://nas.local?x=1",
            "https://nas.local/?x=1",
            "https://nas.local#f",
            "https://nas.local/path",
            "https://nas.local//",
            "https://nas.local; script-src *",
            "https://nas.local script-src",
            "https://nas.local\nx",
            "https://nas.local,evil",
            "https://*.example",
            "https://'self'",
            "https://nas_local",
            "https://nas.local.",
            "https://nas..local",
            "https://-nas.local",
            "https://[::1]",
            "https://nas.local:0",
            "https://nas.local:65536",
            "https://nas.local:8a",
            "https://nas.local:",
            "https://a%2eb",
            "https://nas.local\\@evil.com",
        )
        assertEquals(raw.associateWith { null }, origins(false, *raw))
    }

    @Test
    fun acceptsLoopbackHttpOnlyWhenAllowed() = assertEquals(
        mapOf(
            "http://localhost:8080" to "http://localhost:8080",
            "http://127.0.0.1" to "http://127.0.0.1",
            "http://10.0.2.2" to null,
            "http://localhost.evil.com" to null,
        ),
        origins(true, "http://localhost:8080", "http://127.0.0.1", "http://10.0.2.2", "http://localhost.evil.com"),
    )
}
