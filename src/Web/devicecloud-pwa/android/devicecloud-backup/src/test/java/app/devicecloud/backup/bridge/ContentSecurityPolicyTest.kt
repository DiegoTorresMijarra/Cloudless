package app.devicecloud.backup.bridge

import org.junit.Assert.assertEquals
import org.junit.Test

class ContentSecurityPolicyTest {
    @Test
    fun matchesTheDocumentedPolicyWithBothOrigins() = assertEquals(
        "default-src 'self'; script-src 'self'; style-src 'self' 'unsafe-inline'; " +
            "img-src 'self' blob: data: https://nas.local:8443 https://nas.ts.net; " +
            "media-src 'self' https://nas.local:8443 https://nas.ts.net; " +
            "connect-src 'self' https://nas.local:8443 https://nas.ts.net; " +
            "font-src 'self'; object-src 'none'; frame-src 'none'; base-uri 'none'; form-action 'none'; " +
            "require-trusted-types-for 'script'; trusted-types angular angular#bundler",
        ContentSecurityPolicy.build(listOf("https://nas.local:8443", "https://nas.ts.net"), allowLoopbackHttp = false),
    )

    @Test
    fun allowsNoServerWhenNoneIsConfigured() = assertEquals(
        "default-src 'self'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' blob: data:; " +
            "media-src 'self'; connect-src 'self'; font-src 'self'; object-src 'none'; frame-src 'none'; " +
            "base-uri 'none'; form-action 'none'; require-trusted-types-for 'script'; " +
            "trusted-types angular angular#bundler",
        ContentSecurityPolicy.build(emptyList(), allowLoopbackHttp = false),
    )

    @Test
    fun aStoredValueCannotInjectDirectives() = assertEquals(
        ContentSecurityPolicy.build(listOf("https://nas.local"), allowLoopbackHttp = false),
        ContentSecurityPolicy.build(
            listOf("https://evil.example; script-src *", "https://nas.local", "*", "http://evil.example"),
            allowLoopbackHttp = false,
        ),
    )

    @Test
    fun addsTheHashOfTheInjectedScriptToScriptSrcOnly() {
        val directives = ContentSecurityPolicy
            .build(emptyList(), allowLoopbackHttp = false, inlineScriptHash = "sha256-abc=")
            .split("; ")

        assertEquals(listOf("script-src 'self' 'sha256-abc='"), directives.filter { "sha256" in it })
    }

    @Test
    fun hashesTheScriptCapacitorWritesAfterHeadWithNewlinesNormalised() = assertEquals(
        // echo -en "var a = 1;\nvar b = 2;" | openssl dgst -sha256 -binary | base64
        "sha256-fmd9jcU/wQNvJq35ZiDs4cPIjb7SY461uUbdFALz6PY=",
        ContentSecurityPolicy.inlineScriptHash(
            "<!doctype html><html><head>\n<script type=\"text/javascript\">var a = 1;\r\nvar b = 2;</script>\n</head></html>",
        ),
    )

    @Test
    fun hashesNothingWhenHeadDoesNotStartWithThatScript() = assertEquals(
        null,
        ContentSecurityPolicy.inlineScriptHash("<head><meta><script type=\"text/javascript\">x()</script></head>"),
    )
}
