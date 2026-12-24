package app.devicecloud.engine

import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Test

class JsonAvailabilityTest {
    @Test
    fun jvmTestsUseTheOrgJsonArtifact() {
        assertEquals("a/b", JSONObject("""{"path":"a/b"}""").getString("path"))
    }
}
