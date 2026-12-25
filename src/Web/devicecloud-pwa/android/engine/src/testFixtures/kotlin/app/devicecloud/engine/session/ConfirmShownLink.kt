package app.devicecloud.engine.session

/** Confirms whatever link is pending, for the tests that are not about which one the user saw. */
suspend fun DeviceSession.confirmLink() = confirmLink(checkNotNull(status().account).deviceId)
