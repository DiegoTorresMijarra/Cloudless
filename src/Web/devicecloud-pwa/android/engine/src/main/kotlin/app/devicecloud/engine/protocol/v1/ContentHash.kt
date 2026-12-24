package app.devicecloud.engine.protocol.v1

/** Protocol content hash: `sha256:` followed by 64 lowercase hex digits. */
@JvmInline
value class ContentHash private constructor(val hex: String) {
    override fun toString(): String = PREFIX + hex

    companion object {
        const val PREFIX = "sha256:"
        const val HEX_LENGTH = 64

        fun parse(text: String): ContentHash = ContentHash(text.removePrefix(PREFIX))
    }
}
