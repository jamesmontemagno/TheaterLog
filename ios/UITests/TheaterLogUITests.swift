import XCTest

@MainActor final class TheaterLogUITests: XCTestCase {
    override func setUpWithError() throws { continueAfterFailure = false }

    func testOnboardingAndRecoveryConsent() {
        let app = XCUIApplication()
        app.launchArguments = ["-ui-testing"]
        app.launch()
        XCTAssertTrue(app.staticTexts["welcomeTitle"].waitForExistence(timeout: 10))
        app.buttons["recoverIdentity"].tap()
        XCTAssertTrue(app.secureTextFields["recoveryCodeInput"].waitForExistence(timeout: 3))
        XCTAssertFalse(app.buttons["submitRecovery"].isEnabled)
        app.buttons["Cancel"].tap()
        XCTAssertTrue(app.buttons["createIdentity"].exists)
    }

    func testUnconfiguredAPIShowsActionableErrorNotDemo() {
        let app = XCUIApplication()
        app.launchArguments = ["-ui-testing"]
        app.launch()
        app.buttons["createIdentity"].tap()
        XCTAssertTrue(app.alerts["TheaterLog"].waitForExistence(timeout: 5))
        XCTAssertTrue(app.alerts.staticTexts.matching(NSPredicate(format: "label CONTAINS %@", "THEATERLOG_API_URL")).firstMatch.exists)
        app.alerts.buttons["OK"].tap()
        XCTAssertTrue(app.buttons["createIdentity"].exists)
    }
}
