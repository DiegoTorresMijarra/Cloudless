package app.devicecloud.engine.protocol.v1

/** Protocol content hash: `sha256:` followed by 64 lowercase hex digits. */
@JvmInline
value class ContentHash private constructor(val hex: String) {
    override fun toString(): String = PREFIX + hex

    companion object {
        const val PREFIX = "sha256:"
        const val HEX_LENGTH = 64

        private val FORMAT = Regex("$PREFIX[0-9a-f]{$HEX_LENGTH}")

        /** Exact lowercase prefix and 64 lowercase hex digits; anything else is `invalid_hash`. */
        fun parse(text: String): ContentHash {
            if (!FORMAT.matches(text)) {
                throw ProtocolException(null, ManifestEntryErrorCodes.INVALID_HASH, detail = "Not a content hash: $text")
            }
            return ContentHash(text.substring(PREFIX.length))
        }
    }
}
