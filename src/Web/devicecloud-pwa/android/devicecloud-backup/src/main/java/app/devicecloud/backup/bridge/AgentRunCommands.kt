package app.devicecloud.backup.bridge

import app.devicecloud.engine.platform.PendingUserRun
import app.devicecloud.engine.platform.RunRequest
import app.devicecloud.engine.platform.RunRequestReason
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext

/** «Copiar ahora» and «Detener» of the shell (§7.1 and §7.5). */
internal class AgentRunCommands(private val graph: AgentGraph) : RunCommands {
    /** Without a Job, each enabled one: the first takes the gate and the others leave their order to it. */
    override suspend fun runNow(jobId: String?) {
        val ids = jobId?.let(::listOf)
            ?: graph.store.transaction { jobs().filter { it.enabled }.map { it.jobId } }
        // Noted before the system is asked: what it never starts is found by the next tick (§7.1).
        graph.store.transaction { ids.forEach { putPendingUserRun(PendingUserRun(it, graph.clock.wallNow())) } }
        withContext(Dispatchers.IO) {
            ids.forEach {
                graph.background.enqueueUserInitiatedRun(RunRequest(it, RunRequestReason.UserInitiated))
            }
        }
    }

    override suspend fun stop() = graph.stopByUser().join()
}
