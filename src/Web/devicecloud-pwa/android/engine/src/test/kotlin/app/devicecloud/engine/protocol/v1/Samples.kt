package app.devicecloud.engine.protocol.v1

import java.io.File
import java.math.BigDecimal
import org.json.JSONArray
import org.json.JSONObject

/** The samples generated from DeviceCloud.Contracts; Gradle passes their folder to the tests. */
object Samples {
    val folder = File(checkNotNull(System.getProperty("devicecloud.protocolSamples")) { "The samples folder is not set." })

    fun names(): Set<String> = folder.list().orEmpty().toSet()

    fun cases(name: String): List<JSONObject> = JSONArray(File(folder, name).readText()).objects()

    fun constants(): JSONObject = JSONObject(File(folder, "constants.json").readText())

    fun JSONArray.objects(): List<JSONObject> = List(length()) { getJSONObject(it) }

    fun problem(code: String): JSONObject = cases("problems.json").first { it.getString("code") == code }

    /** Null when both documents say the same; otherwise the first difference. A null member and a missing one differ. */
    fun difference(expected: Any?, actual: Any?, path: String = "$"): String? = when {
        expected is JSONObject && actual is JSONObject -> {
            val names = expected.memberNames() + actual.memberNames()
            names.firstNotNullOfOrNull { name ->
                when {
                    !actual.has(name) -> "$path.$name is missing"
                    !expected.has(name) -> "$path.$name is not in the sample"
                    else -> difference(expected.get(name), actual.get(name), "$path.$name")
                }
            }
        }
        expected is JSONArray && actual is JSONArray ->
            if (expected.length() != actual.length()) {
                "$path has ${actual.length()} items instead of ${expected.length()}"
            } else {
                (0 until expected.length()).firstNotNullOfOrNull { difference(expected.get(it), actual.get(it), "$path[$it]") }
            }
        expected is Number && actual is Number ->
            if (BigDecimal(expected.toString()).compareTo(BigDecimal(actual.toString())) == 0) null else "$path: $actual instead of $expected"
        expected == actual || (expected == JSONObject.NULL && actual == JSONObject.NULL) -> null
        else -> "$path: $actual instead of $expected"
    }

    private fun JSONObject.memberNames(): Set<String> = keys().asSequence().map { it as String }.toSet()
}
