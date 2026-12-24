package app.devicecloud.engine.platform

import app.devicecloud.engine.platform.contract.SourceReaderContract
import app.devicecloud.engine.platform.contract.SourceReaderHarness
import kotlinx.coroutines.flow.toList
import org.junit.Assert.assertTrue
import org.junit.Test
import org.junit.runner.JUnitCore
import org.junit.runner.Request
import org.junit.runners.BlockJUnit4ClassRunner

/** The suite must fail against readers that are wrong on purpose. */
class SourceReaderContractDetectionTest {
    /** Reports as missing whatever the scan does not list: skips every condition of rule B2. */
    private class TrustsTheScan(private val real: SourceReader) : SourceReader by real {
        override suspend fun confirmMissing(source: SourceRef, relativePath: String, probe: ProbeCache) =
            if (real.enumerate(source).toList().any { it.relativePath == relativePath }) {
                MissingCheck.Present
            } else {
                MissingCheck.Missing
            }
    }

    /** Takes the current identity as the baseline. */
    private class ForgetsTheBaseline(private val real: SourceReader) : SourceReader by real {
        override suspend fun confirmMissing(source: SourceRef, relativePath: String, probe: ProbeCache): MissingCheck {
            val current = real.probe(source, null) as? SourceProbe.Ok ?: return MissingCheck.Unknown
            return real.confirmMissing(source, relativePath, ProbeCache(mapOf(source to current.identity)))
        }
    }

    private fun failuresWith(defect: (SourceReader) -> SourceReader): Set<String> {
        val runner = object : BlockJUnit4ClassRunner(SourceReaderContract::class.java) {
            override fun createTest(): Any = object : SourceReaderContract() {
                override fun newHarness(): SourceReaderHarness {
                    val harness = TreeHarness()
                    return object : SourceReaderHarness() {
                        override val reader = defect(harness.reader)
                        override val source = harness.source
                        override val foreignClientPath = harness.foreignClientPath
                        override val unsupported = harness.unsupported
                        override fun write(path: String, content: ByteArray, mtime: java.time.Instant) =
                            harness.write(path, content, mtime)
                        override fun delete(path: String) = harness.delete(path)
                        override fun deleteRoot() = harness.deleteRoot()
                        override fun unmountVolume() = harness.unmountVolume()
                        override fun revokeAccess() = harness.revokeAccess()
                        override fun changeIdentity() = harness.changeIdentity()
                        override fun failContent(path: String) = harness.failContent(path)
                        override fun failListing(path: String) = harness.failListing(path)
                        override fun failProbe() = harness.failProbe()
                        override fun documentSource(name: String, content: ByteArray) =
                            harness.documentSource(name, content)
                    }
                }
            }
        }
        return JUnitCore().run(Request.runner(runner)).failures.map { it.description.methodName }.toSet()
    }

    private fun assertDetects(failures: Set<String>, vararg expected: String) =
        assertTrue("not detected: ${expected.toSet() - failures}", failures.containsAll(expected.toSet()))

    @Test
    fun aReaderThatTrustsTheScanFailsEveryCondition() {
        assertDetects(
            failuresWith(::TrustsTheScan),
            "withoutBaselineIsUnknown",
            "otherIdentityThanTheBaselineIsUnknown",
            "removedRootIsUnknown",
            "unmountedVolumeIsUnknown",
            "revokedAccessIsUnknown",
            "failingListingOfTheParentIsUnknown",
            "failingListingOfAnAncestorIsUnknown",
            "documentSourceNeverReportsMissing",
        )
    }

    @Test
    fun aReaderThatForgetsTheBaselineFails() {
        assertDetects(
            failuresWith(::ForgetsTheBaseline),
            "withoutBaselineIsUnknown",
            "otherIdentityThanTheBaselineIsUnknown",
        )
    }
}
