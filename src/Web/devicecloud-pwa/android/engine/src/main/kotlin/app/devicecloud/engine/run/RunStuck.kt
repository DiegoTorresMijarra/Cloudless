package app.devicecloud.engine.run

import java.io.IOException

/** The run of one Job cannot go on for now, though the server answers: the other Jobs can (§7.3). */
class RunStuck(message: String) : IOException(message)

/** The config key of how many slices in a row a Job has been stuck in, followed by its id. */
const val JOB_FAILURES = "job.failures:"
