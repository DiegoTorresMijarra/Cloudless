package app.devicecloud.engine.run

import app.devicecloud.engine.platform.LocalRun
import org.json.JSONObject

/**
 * Mark of a local run whose server run may hold uploads the device does not know. It stays until the whole listing has
 * been stored, so that an adoption cut in the middle is done again.
 */
internal object PendingAdoption {
    private const val KEY = "adoptPending"

    val MARK: String = JSONObject().put(KEY, true).toString()

    fun marked(run: LocalRun?): Boolean = run?.statsJson?.let { JSONObject(it).optBoolean(KEY) } == true

    fun clear(run: LocalRun): LocalRun =
        run.copy(statsJson = JSONObject(run.statsJson ?: "{}").apply { remove(KEY) }.toString())
}
