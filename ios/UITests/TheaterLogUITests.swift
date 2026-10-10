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

    func testDemoLaunchAndLocalLogging() {
        let app = XCUIApplication()
        app.launchArguments = ["-ui-testing", "-ui-testing-demo"]
        app.launch()
        XCTAssertTrue(app.staticTexts["demoModeBanner"].waitForExistence(timeout: 10))
        XCTAssertFalse(app.buttons["createIdentity"].exists)
        app.tabBars.buttons["Log"].tap()
        let movie = app.buttons.matching(NSPredicate(format: "identifier BEGINSWITH %@", "log-movie-")).firstMatch
        XCTAssertTrue(movie.waitForExistence(timeout: 5))
        movie.tap()
        let locationMode = app.segmentedControls["viewingLocationMode"]
        XCTAssertTrue(locationMode.waitForExistence(timeout: 5))
        let location = app.textFields["visitLocation"]
        XCTAssertTrue(location.waitForExistence(timeout: 5))
        XCTAssertEqual(location.value as? String, "Cinema")
        locationMode.buttons["At home"].tap()
        XCTAssertFalse(location.isEnabled)
        XCTAssertEqual(location.value as? String, "Home")
        locationMode.buttons["At cinema"].tap()
        XCTAssertTrue(location.isEnabled)
        XCTAssertEqual(location.value as? String, "Cinema")
        locationMode.buttons["At home"].tap()
        app.buttons["reaction-amazing"].tap()
        app.buttons["saveVisit"].tap()
        app.tabBars.buttons["Diary"].tap()
        let demoEntry = app.buttons.matching(NSPredicate(format: "identifier BEGINSWITH %@", "diary-entry-")).firstMatch
        XCTAssertTrue(demoEntry.waitForExistence(timeout: 5))
        XCTAssertTrue(demoEntry.label.contains("Home"))
        XCTAssertFalse(app.alerts["TheaterLog"].exists)
        app.tabBars.buttons["Settings"].tap()
        XCTAssertTrue(app.buttons["Reset demo data"].waitForExistence(timeout: 5))
        app.buttons["Reset demo data"].tap()
        XCTAssertFalse(app.alerts["TheaterLog"].exists)
    }

    func testDiscoverSwitchesBetweenUpcomingAndRecentSearchResults() {
        let app = XCUIApplication()
        app.launchArguments = ["-ui-testing", "-ui-testing-demo"]
        app.launch()
        app.tabBars.buttons["Discover"].tap()
        let sections = app.segmentedControls["discoverSection"]
        XCTAssertTrue(sections.waitForExistence(timeout: 5))
        XCTAssertTrue(app.buttons["movie-329865"].waitForExistence(timeout: 5))
        sections.buttons["Recent Searches"].tap()
        XCTAssertTrue(app.staticTexts["No recent searches"].waitForExistence(timeout: 5))
        XCTAssertFalse(app.buttons["movie-329865"].exists)
        sections.buttons["Upcoming"].tap()
        XCTAssertTrue(app.buttons["movie-329865"].waitForExistence(timeout: 5))
    }

    func testLogEditAndDeleteIsolatedDiaryVisits() {
        let app = XCUIApplication()
        app.launchArguments = ["-ui-testing", "-ui-testing-diary"]
        app.launch()
        XCTAssertTrue(app.tabBars.buttons["Log"].waitForExistence(timeout: 10))
        app.tabBars.buttons["Log"].tap()
        XCTAssertTrue(app.buttons["log-movie-42"].waitForExistence(timeout: 5))
        app.buttons["log-movie-42"].tap()
        app.buttons["reaction-amazing"].tap()
        app.buttons["saveVisit"].tap()
        let sheetDismissed = XCTNSPredicateExpectation(
            predicate: NSPredicate(format: "exists == false"), object: app.buttons["saveVisit"])
        XCTAssertEqual(XCTWaiter.wait(for: [sheetDismissed], timeout: 15), .completed)
        XCTAssertTrue(app.tabBars.buttons["Diary"].waitForExistence(timeout: 5))
        app.tabBars.buttons["Diary"].tap()

        let entries = app.buttons.matching(NSPredicate(format: "identifier BEGINSWITH %@", "diary-entry-"))
        let twoEntries = XCTNSPredicateExpectation(predicate: NSPredicate(format: "count == 2"), object: entries)
        XCTAssertEqual(XCTWaiter.wait(for: [twoEntries], timeout: 15), .completed)

        let original = app.buttons["diary-entry-00000000-0000-0000-0000-000000000042"]
        original.tap()
        XCTAssertTrue(app.buttons["reaction-liked"].isSelected)
        app.buttons["reaction-fine"].tap()
        app.buttons["saveVisit"].tap()
        let editSheetDismissed = XCTNSPredicateExpectation(
            predicate: NSPredicate(format: "exists == false"), object: app.buttons["saveVisit"])
        XCTAssertEqual(XCTWaiter.wait(for: [editSheetDismissed], timeout: 15), .completed)
        let editedEntry = XCTNSPredicateExpectation(
            predicate: NSPredicate(format: "label CONTAINS %@", "Fine"), object: original)
        XCTAssertEqual(XCTWaiter.wait(for: [editedEntry], timeout: 15), .completed)

        original.swipeLeft()
        let deleteAction = app.buttons["Delete"]
        if !deleteAction.waitForExistence(timeout: 3) { original.swipeLeft() }
        XCTAssertTrue(deleteAction.waitForExistence(timeout: 10))
        deleteAction.tap()
        let confirmDelete = app.buttons["Delete visit"]
        XCTAssertTrue(confirmDelete.waitForExistence(timeout: 5))
        confirmDelete.tap()
        let oneEntry = XCTNSPredicateExpectation(predicate: NSPredicate(format: "count == 1"), object: entries)
        XCTAssertEqual(XCTWaiter.wait(for: [oneEntry], timeout: 15), .completed)
        XCTAssertFalse(original.exists)
    }
}
