package app.devicecloud.backup.bridge

import org.junit.Assert.assertEquals
import org.junit.Test

class AgentGraphTest {
    @Test
    fun theSignInProcessHasNoAgent() = assertEquals(
        listOf(true, false),
        listOf("app.devicecloud.android", "app.devicecloud.android:auth")
            .map { runCatching { AgentGraph.requireAgentProcess(it) }.isSuccess },
    )
}
