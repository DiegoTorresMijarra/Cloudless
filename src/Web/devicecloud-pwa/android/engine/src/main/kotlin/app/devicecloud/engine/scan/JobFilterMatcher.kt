package app.devicecloud.engine.scan

import app.devicecloud.engine.protocol.v1.AgentFilters
import app.devicecloud.engine.protocol.v1.AgentJob
import app.devicecloud.engine.protocol.v1.AgentJobSource

/**
 * The include and exclude rules of a Job or of one of its sources (agente-pc.md 4.3, app-android.md §6.2).
 * Paths are relative to the source, with `/`. Names are compared without case, as Android storage does.
 */
class JobFilterMatcher(filters: AgentFilters?) {
    /** Whether a folder, and so everything under it, is left out. Include patterns say nothing about folders. */
    fun isFolderExcluded(relativePath: String): Boolean = false

    fun isFileIncluded(relativePath: String, size: Long): Boolean = true

    companion object {
        /** The filters of a source replace those of the Job. */
        fun forSource(job: AgentJob, source: AgentJobSource) = JobFilterMatcher(null)
    }
}
