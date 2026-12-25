package app.devicecloud.backup.platform

/**
 * A test that sets a PIN and locks the device. A failure to unlock it would break every test after it, so
 * `android/emulator-tests.sh` runs these apart, after all the others.
 */
annotation class LocksTheDevice
