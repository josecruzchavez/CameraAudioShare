import XCTest
@testable import ShareCameraAudioReceiver

final class ReleaseCheckerTests: XCTestCase {
    func testComparesNumericVersions() {
        XCTAssertTrue(ReleaseChecker.isNewer("v1.10.0", than: "1.9.9"))
        XCTAssertTrue(ReleaseChecker.isNewer("1.2.1", than: "1.2.0"))
        XCTAssertFalse(ReleaseChecker.isNewer("1.2.0", than: "1.2.0"))
        XCTAssertFalse(ReleaseChecker.isNewer("1.1.9", than: "1.2.0"))
        XCTAssertFalse(ReleaseChecker.isNewer("1.2", than: "1.1.9"))
    }

    func testExtractsIndependentMacOSVersionFromReleaseNotes() {
        let notes = """
        Windows Sender: 2.4.0
        macOS Receiver: 0.9.4
        """

        XCTAssertEqual(ReleaseChecker.macOSVersion(fromReleaseNotes: notes), "0.9.4")
    }

    func testExtractsVersionFromFormattedReleaseNotes() {
        XCTAssertEqual(
            ReleaseChecker.macOSVersion(fromReleaseNotes: "**macOS Receiver:** `v1.0.0`"),
            "1.0.0"
        )
    }

    func testRejectsMissingOrInvalidMacOSVersion() {
        XCTAssertNil(ReleaseChecker.macOSVersion(fromReleaseNotes: "Windows Sender: 2.4.0"))
        XCTAssertNil(ReleaseChecker.macOSVersion(fromReleaseNotes: "macOS Receiver: v1.0"))
    }
}
