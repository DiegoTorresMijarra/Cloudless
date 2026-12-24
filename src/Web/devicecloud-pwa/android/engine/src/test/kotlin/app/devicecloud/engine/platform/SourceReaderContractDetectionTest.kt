package app.devicecloud.engine.platform

import app.devicecloud.engine.platform.contract.SourceCapability
import app.devicecloud.engine.platform.contract.SourceReaderContract
import app.devicecloud.engine.platform.contract.SourceReaderHarness
import app.devicecloud.engine.platform.fakes.FakeFileSystem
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
        override suspend fun confirmMissing(
            source: SourceRef,
            folder: String,
            names: Set<String>,
            probe: ProbeCache,
        ): Map<String, MissingCheck> {
            val listed = real.enumerate(source).toList().map { it.relativePath }.toSet()
            return names.associateWith {
                val path = if (folder.isEmpty()) it else "$folder/$it"
                if (path in listed) MissingCheck.Present else MissingCheck.Missing
            }
        }
    }

    /** Takes the current identity as the baseline. */
    private class ForgetsTheBaseline(private val real: SourceReader) : SourceReader by real {
        override suspend fun confirmMissing(
            source: SourceRef,
            folder: String,
            names: Set<String>,
            probe: ProbeCache,
        ): Map<String, MissingCheck> {
            val current = real.probe(source, null) as? SourceProbe.Ok
                ?: return names.associateWith { MissingCheck.Unknown }
            return real.confirmMissing(source, folder, names, ProbeCache(mapOf(source to current.identity)))
        }
    }

    /** Accepts the new version of a volume as if it were the one of the baseline. */
    private class IgnoresChangedVolumes(private val real: SourceReader) : SourceReader by real {
        override suspend fun confirmMissing(
            source: SourceRef,
            folder: String,
            names: Set<String>,
            probe: ProbeCache,
        ): Map<String, MissingCheck> {
            val baseline = probe.baseline(source) ?: return names.associateWith { MissingCheck.Unknown }
            val current = (real.probe(source, baseline) as? SourceProbe.Ok)?.identity?.volumes.orEmpty()
            val accepted = baseline.copy(volumes = baseline.volumes.mapValues { current[it.key] ?: it.value })
            return real.confirmMissing(source, folder, names, ProbeCache(mapOf(source to accepted)))
        }
    }

    /** When the root is gone, keeps climbing and lists its parent. */
    private class ClimbsAboveTheRoot(private val real: SourceReader, private val files: FakeFileSystem) :
        SourceReader by real {
        override suspend fun confirmMissing(
            source: SourceRef,
            folder: String,
            names: Set<String>,
            probe: ProbeCache,
        ): Map<String, MissingCheck> {
            val volume = source.clientPath.substringAfter("//").substringBefore('/')
            val root = source.clientPath.substringAfter("//").substringAfter('/')
            val top = files.find(volume, "")
            if (probe.baseline(source) == null || top == null || files.find(volume, root) != null) {
                return real.confirmMissing(source, folder, names, probe)
            }
            return names.associateWith { MissingCheck.Missing }
        }
    }

    private fun failures(harness: () -> SourceReaderHarness): Set<String> {
        val runner = object : BlockJUnit4ClassRunner(SourceReaderContract::class.java) {
            override fun createTest(): Any = object : SourceReaderContract() {
                override fun newHarness(): SourceReaderHarness = harness()
            }
        }
        return JUnitCore().run(Request.runner(runner)).failures.map { it.description.methodName }.toSet()
    }

    private fun failuresWith(defect: (SourceReader) -> SourceReader) =
        failures { TreeHarness({ reader, _ -> defect(reader) }) }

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

    @Test
    fun aReaderThatIgnoresChangedVolumesFails() {
        assertDetects(
            failures { MediaHarness({ reader, _ -> IgnoresChangedVolumes(reader) }) },
            "changedSecondVolumeIsUnknownWhileThePrimaryStillReportsMissing",
        )
    }

    @Test
    fun aReaderThatClimbsAboveTheRootFails() {
        assertDetects(
            failures { TreeHarness(::ClimbsAboveTheRoot) },
            "removedRootIsUnknown",
            "rootRemovedAfterTheBatchProbeIsUnknown",
        )
    }

    @Test
    fun aHarnessCannotSkipAConditionOfRuleB2() {
        assertDetects(
            failures { TreeHarness(skipped = setOf(SourceCapability.FailListing)) },
            "onlyWhatItsKindLacksIsSkipped",
        )
    }
}
