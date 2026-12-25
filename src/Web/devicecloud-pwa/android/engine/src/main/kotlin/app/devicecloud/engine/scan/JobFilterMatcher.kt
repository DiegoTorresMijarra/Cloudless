package app.devicecloud.engine.scan

import app.devicecloud.engine.protocol.v1.AgentFilters
import app.devicecloud.engine.protocol.v1.AgentJob
import app.devicecloud.engine.protocol.v1.AgentJobSource

/**
 * Filters of a Job or source (agente-pc.md §4.2 and §4.3), with the semantics of the .NET agent and always
 * ignoring case. Both are tested with `tests/Fixtures/job-filters/cases.json`.
 */
class JobFilterMatcher(filters: AgentFilters?) {
    private val include = filters?.include.orEmpty().map(::SegmentGlob)
    private val exclude = filters?.exclude.orEmpty().map(::SegmentGlob)
    private val excludeHidden = filters?.excludeHidden ?: false
    private val maxSize = filters?.maxFileSizeBytes

    /** Whether the folder, or one above it, is excluded: it is not walked and nothing under it counts. */
    fun isFolderExcluded(relativePath: String): Boolean {
        var end = 0
        while (end <= relativePath.length) {
            val slash = relativePath.indexOf('/', end).let { if (it < 0) relativePath.length else it }
            val name = relativePath.substring(end, slash)
            val prefix = relativePath.substring(0, slash)
            if (name.isNotEmpty() && (excludeHidden && name.startsWith('.') || exclude.any { it.matches(prefix) })) {
                return true
            }
            end = slash + 1
        }
        return false
    }

    fun isFileIncluded(relativePath: String, size: Long): Boolean {
        val folder = relativePath.substringBeforeLast('/', "")
        if (folder.isNotEmpty() && isFolderExcluded(folder)) return false
        if (excludeHidden && relativePath.substringAfterLast('/').startsWith('.')) return false
        if (exclude.any { it.matches(relativePath) }) return false
        if (maxSize != null && size > maxSize) return false
        return include.isEmpty() || include.any { it.matches(relativePath) }
    }

    companion object {
        /** The filters of the source replace the ones of the Job. */
        fun forSource(job: AgentJob, source: AgentJobSource) = JobFilterMatcher(source.filters ?: job.filters)
    }
}

/** A glob matched segment by segment: `*` and `?` stay within a segment, `**` crosses them. */
private class SegmentGlob(pattern: String) {
    private val segments: List<String> = parse(pattern)

    fun matches(path: String): Boolean {
        val names = path.split('/')
        // reached[n]: the segments of the pattern seen so far can consume exactly the first n names.
        var reached = BooleanArray(names.size + 1).also { it[0] = true }
        segments.forEachIndexed { position, segment ->
            val next = BooleanArray(names.size + 1)
            if (segment == ANY_DEPTH) {
                // A trailing `**` asks for something under what precedes it.
                val atLeast = if (position == segments.lastIndex && position > 0) 1 else 0
                val first = reached.indexOfFirst { it }
                if (first >= 0) for (n in first + atLeast..names.size) next[n] = true
            } else {
                for (n in 0 until names.size) if (reached[n] && wildcard(segment, names[n])) next[n + 1] = true
            }
            reached = next
        }
        return reached[names.size]
    }

    private fun wildcard(pattern: String, name: String): Boolean {
        var p = 0
        var n = 0
        var star = -1
        var resume = 0
        while (n < name.length) {
            when {
                p < pattern.length && pattern[p] == '*' -> {
                    star = p++
                    resume = n
                }
                p < pattern.length && (pattern[p] == '?' || same(pattern[p], name[n])) -> {
                    p++
                    n++
                }
                star >= 0 -> {
                    p = star + 1
                    n = ++resume
                }
                else -> return false
            }
        }
        while (p < pattern.length && pattern[p] == '*') p++
        return p == pattern.length
    }

    private fun same(a: Char, b: Char) = a.uppercaseChar() == b.uppercaseChar()

    private companion object {
        const val ANY_DEPTH = "**"

        fun parse(pattern: String): List<String> {
            val parts = (if (pattern.endsWith('/')) "$pattern$ANY_DEPTH" else pattern).split('/')
            val rest = parts.dropWhile { it == "" || it == "." }.dropLastWhile { it == "" }
            return rest.flatMap {
                when {
                    it == "" || it == "*.*" -> listOf("*")
                    // `**.log` is any depth and then `*.log`.
                    it.length > 2 && it.startsWith(ANY_DEPTH) -> listOf(ANY_DEPTH, it.substring(1))
                    else -> listOf(it)
                }
            }
        }
    }
}
