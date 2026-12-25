package app.devicecloud.backup.bridge

/** «Copiar ahora» and «Detener» of the shell (§7.1 and §7.5). */
internal class AgentRunCommands(private val graph: AgentGraph) : RunCommands {
    override suspend fun runNow(jobId: String?) = Unit

    override suspend fun stop() = Unit
}
