package app.devicecloud.engine.scan

import app.devicecloud.engine.protocol.v1.AgentFilters
import app.devicecloud.engine.protocol.v1.AgentJobSource
import java.io.File
import org.json.JSONArray
import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test

/** The table shared with the PC agent: the `android` value of every row. */
class JobFilterMatcherTest {
    private val cases: List<JSONObject> = JSONObject(File(System.getProperty("devicecloud.jobFilterCases")!!).readText())
        .getJSONArray("cases").let { rows -> (0 until rows.length()).map(rows::getJSONObject) }

    private fun JSONArray.strings() = (0 until length()).map(::getString)

    @Test
    fun everyRowSaysWhatAndroidDoes() {
        assertTrue(cases.isNotEmpty())
        val missing = cases.filterNot { it.getJSONObject("expected").has("android") }.map { it.getString("name") }
        assertEquals(emptyList<String>(), missing)
    }

    @Test
    fun sharedTable() {
        val failures = cases.mapNotNull { case ->
            val matcher = JobFilterMatcher(
                AgentFilters(
                    include = case.getJSONArray("include").strings(),
                    exclude = case.getJSONArray("exclude").strings(),
                    maxFileSizeBytes = if (case.isNull("maxFileSizeBytes")) null else case.getLong("maxFileSizeBytes"),
                    excludeHidden = case.getBoolean("excludeHidden"),
                ),
            )
            val path = case.getString("path")
            val actual = when (val type = case.getString("type")) {
                "file" -> matcher.isFileIncluded(path, case.getLong("size"))
                "directory" -> !matcher.isFolderExcluded(path)
                else -> error("Unknown type $type")
            }
            val expected = case.getJSONObject("expected").optBoolean("android")
            if (actual == expected) null else "${case.getString("name")}: expected $expected"
        }
        assertEquals(emptyList<String>(), failures)
    }

    @Test
    fun theFiltersOfASourceReplaceThoseOfTheJob() {
        val job = aJob(filters = AgentFilters(listOf("*.jpg"), emptyList(), null, false))
        val own = AgentJobSource("docs", "mem-tree://primary/Docs", AgentFilters(listOf("*.txt"), emptyList(), null, false))
        val inherits = AgentJobSource("photos", "mem-tree://primary/DCIM", null)

        assertTrue(JobFilterMatcher.forSource(job, own).isFileIncluded("a.txt", 1))
        assertEquals(false, JobFilterMatcher.forSource(job, own).isFileIncluded("a.jpg", 1))
        assertEquals(false, JobFilterMatcher.forSource(job, inherits).isFileIncluded("a.txt", 1))
    }
}
