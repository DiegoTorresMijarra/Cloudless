package app.devicecloud.engine.protocol.v1

import java.time.Instant
import org.json.JSONArray
import org.json.JSONObject

// Only the part of org.json that the one of Android also has: the engine compiles against the other one.

internal fun JSONObject.putNullable(name: String, value: Any?): JSONObject = put(name, value ?: JSONObject.NULL)

internal fun JSONObject.putPresent(name: String, value: Any?): JSONObject = if (value == null) this else put(name, value)

internal fun array(values: List<Any>): JSONArray = JSONArray().also { array -> values.forEach { array.put(it) } }

internal fun <T> JSONObject.read(dto: String, block: DtoReader.() -> T): T = DtoReader(dto, this).block()

/** Reads the members of one DTO, without the coercions of `org.json`; a member of the wrong type is a protocol error. */
internal class DtoReader(private val dto: String, private val json: JSONObject) {
    fun string(name: String): String = required(name, optionalString(name))

    fun int(name: String): Int = required(name, optionalInt(name))

    fun long(name: String): Long = required(name, optionalLong(name))

    fun boolean(name: String): Boolean = required(name, optionalBoolean(name))

    fun instant(name: String): Instant = ProtocolDates.parse(string(name))

    fun hash(name: String): ContentHash = ContentHash.parse(string(name))

    /** A digest the server may send as stored, without its prefix (the pending uploads of a Run). */
    fun storedHash(name: String): ContentHash =
        ContentHash.parse(ContentHash.PREFIX + string(name).removePrefix(ContentHash.PREFIX))

    fun optionalString(name: String): String? = member(name) { it as? String }

    fun optionalBoolean(name: String): Boolean? = member(name) { it as? Boolean }

    fun optionalInt(name: String): Int? = member(name) { whole(it)?.takeIf { n -> n in Int.MIN_VALUE..Int.MAX_VALUE }?.toInt() }

    fun optionalLong(name: String): Long? = member(name, ::whole)

    fun optionalInstant(name: String): Instant? = optionalString(name)?.let(ProtocolDates::parse)

    fun <E : Enum<E>> enumeration(name: String, values: List<E>, wire: (E) -> String): E =
        required(name, optionalEnumeration(name, values, wire))

    fun <E : Enum<E>> optionalEnumeration(name: String, values: List<E>, wire: (E) -> String): E? {
        val text = optionalString(name) ?: return null
        return values.firstOrNull { wire(it) == text } ?: fail("$name has an unknown value: $text")
    }

    fun <T : Any> dto(name: String, read: (JSONObject) -> T): T = required(name, optionalDto(name, read))

    fun <T : Any> optionalDto(name: String, read: (JSONObject) -> T): T? = member(name) { it as? JSONObject }?.let(read)

    fun <T : Any> list(name: String, read: (JSONObject) -> T): List<T> = items(name) { (it as? JSONObject)?.let(read) }

    fun strings(name: String): List<String> = items(name) { it as? String }

    fun optionalStrings(name: String): List<String>? = if (json.isNull(name)) null else strings(name)

    fun ints(name: String): List<Int> = items(name) { whole(it)?.toInt() }

    fun counts(name: String): Map<String, Int> {
        val map = required(name, member(name) { it as? JSONObject })
        return map.keys().asSequence().map { it as String }
            .associateWith { key -> whole(map.get(key))?.toInt() ?: fail("$name.$key is not a number") }
    }

    private fun <T : Any> items(name: String, read: (Any) -> T?): List<T> {
        val array = required(name, member(name) { it as? JSONArray })
        return List(array.length()) { read(array.get(it)) ?: fail("$name[$it] has the wrong type") }
    }

    /** Null when the member is missing or null. */
    private fun <T : Any> member(name: String, convert: (Any) -> T?): T? {
        val value = json.opt(name)
        if (value == null || value == JSONObject.NULL) return null
        return convert(value) ?: fail("$name has the wrong type")
    }

    private fun whole(value: Any): Long? =
        (value as? Number)?.takeIf { it.toDouble() == it.toLong().toDouble() }?.toLong()

    private fun <T : Any> required(name: String, value: T?): T = value ?: fail("$name is missing")

    private fun fail(reason: String): Nothing = throw ProtocolException(null, null, detail = "$dto: $reason")
}
