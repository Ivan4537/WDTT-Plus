package com.wdtt.plus

internal const val ACTION_SHOW_TUNNEL_STATUS = "com.wdtt.plus.action.SHOW_TUNNEL_STATUS"

/** Availability confirmed by the authenticated server, never inferred from silence. */
enum class ClientTrafficStatus(val wireValue: String, val title: String, val message: String) {
    AVAILABLE("available", "Передача данных снова разрешена", "Сервер снял ограничение передачи данных по этому профилю."),
    QUOTA_EXHAUSTED(
        "quota_exhausted", "Квота трафика исчерпана",
        "Передача данных по этому профилю приостановлена. Обратитесь к администратору, выдавшему доступ. После восстановления квоты передача возобновится автоматически.",
    ),
    QUOTA_DOWNLOAD_EXHAUSTED("quota_download_exhausted", "Квота приёма исчерпана", "Лимит скачивания на устройство исчерпан. Приём данных остановлен; работа соединений может быть нарушена в обоих направлениях. Обратитесь к администратору, выдавшему доступ. После восстановления квоты передача возобновится автоматически."),
    QUOTA_UPLOAD_EXHAUSTED("quota_upload_exhausted", "Квота отдачи исчерпана", "Лимит отправки с устройства исчерпан. Отдача данных остановлена; работа соединений может быть нарушена в обоих направлениях. Обратитесь к администратору, выдавшему доступ. После восстановления квоты передача возобновится автоматически."),
    QUOTA_BOTH_EXHAUSTED("quota_both_exhausted", "Квоты приёма и отдачи исчерпаны", "Оба лимита трафика по этому профилю исчерпаны. Обратитесь к администратору, выдавшему доступ. После восстановления квоты передача возобновится автоматически."),
    PAUSED(
        "paused", "Передача данных приостановлена сервером",
        "Сервер временно приостановил передачу данных по этому профилю. Если ограничение сохраняется, обратитесь к администратору, выдавшему доступ.",
    );

    val blocked: Boolean get() = this != AVAILABLE
    val issue: ConnectionIssue? get() = if (blocked) ConnectionIssue(title, message) else null

    companion object {
        fun parse(line: String): ClientTrafficStatus? = entries.firstOrNull {
            line == "TRAFFIC_STATUS_V1|${it.wireValue}"
        }
    }
}

internal fun clientTrafficStatusLog(previous: ClientTrafficStatus?, current: ClientTrafficStatus): String? =
    if (previous == current || previous == null && !current.blocked) null
    else "[ДОСТУП] ${current.title}. ${current.message}"

internal fun isTrafficStallIssue(issue: ConnectionIssue?): Boolean =
    issue?.kind == ConnectionIssueKind.GENERAL && issue.title in setOf(
        "Нет ответа на пользовательский трафик", "Трафик туннеля остановился",
    )
