package com.wdtt.plus

/** Display names are independent of the installed package and the server protocol. */
internal object AppBranding {
    const val NAME = "TARVIS"
    const val PREVIOUS_NAME = "WDTT Plus"
    const val DEFAULT_PROXY_USERNAME = "tarvis"
    const val COMPATIBILITY_MESSAGE =
        "Совместимость с WDTT Plus сохранена: прежние профили, ссылки и серверы работают. " +
            "Устанавливать, обновлять и обслуживать сервер можно привычным способом."

    // Rewrite human-readable branding only. Links, wire identifiers and action
    // tokens must keep their original values, including links inside a message.
    private val displayBrand = Regex(
        """[A-Za-z][A-Za-z0-9+.-]*://[^\s"'<>]+|(?<![\p{L}\p{N}_./:@\\-])WDTT(?:[ -]Plus)?(?![\p{L}\p{N}_/@\\-]|\.[\p{L}\p{N}_])""",
    )

    fun display(text: String): String = displayBrand.replace(text) { match ->
        when {
            match.value == "WDTT" || match.value == "WDTT Plus" || match.value == "WDTT-Plus" -> NAME
            else -> match.value
        }
    }
}
