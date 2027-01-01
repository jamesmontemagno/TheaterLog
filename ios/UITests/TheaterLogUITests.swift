import XCTest

@MainActor final class TheaterLogUITests: XCTestCase {
    private enum DemoTideglassFixture {
        static let buttonIdentifier = "movie-329865"
        static let releaseDate = "June 13, 2025"
        static let runtime = "1 hr 56 min"
        static let genres = "Drama, Mystery"
    }

    override func setUpWithError() throws { continueAfterFailure = false }

    private func reveal(_ element: XCUIElement, in app: XCUIApplication) {
        for _ in 0..<12 {
            if element.isHittable { return }
            app.swipeUp()
        }
    }

    /// Adding from the toolbar asks whether to share with the crew; keep the movie private when it appears.
    private func keepNewWishlistMoviePrivate(in app: XCUIApplication) {
        let keep = app.buttons["Keep private"]
        if keep.waitForExistence(timeout: 2) { keep.tap() }
    }

    private func openLogMovie(in app: XCUIApplication) {
        app.tabBars.buttons["My Log"].tap()
        app.buttons["openLogMovie"].tap()
    }

    private func returnToMyLog(in app: XCUIApplication) {
        app.navigationBars.buttons.element(boundBy: 0).tap()
        app.navigationBars.buttons.element(boundBy: 0).tap()
    }

    private func checkTabSelections(in app: XCUIApplication, theme: String) {
        for name in ["Discover", "My Log", "Circle"] {
            let tab = app.tabBars.buttons[name]
            XCTAssertTrue(tab.waitForExistence(timeout: 5))
            tab.tap()
            let selected = XCTNSPredicateExpectation(predicate: NSPredicate(format: "selected == true"), object: tab)
            XCTAssertEqual(XCTWaiter.wait(for: [selected], timeout: 5), .completed)
            let screenshot = XCTAttachment(screenshot: app.screenshot())
            screenshot.name = "\(theme)-\(name)-selected"
            screenshot.lifetime = .keepAlways
            add(screenshot)
        }
    }

    func testAppearanceChangesImmediatelyAndPersistsAcrossLaunches() {
        let app = XCUIApplication()
        app.launchArguments = ["-ui-testing", "-ui-testing-demo"]
        app.launch()
        let settings = app.buttons["openSettings"]
        XCTAssertTrue(settings.waitForExistence(timeout: 10))
        checkTabSelections(in: app, theme: "automatic")
        settings.tap()
        let automatic = app.buttons["appearance-automatic"]
        let light = app.buttons["appearance-light"]
        let midnight = app.buttons["appearance-midnight"]
        let retro = app.buttons["appearance-retroWeb"]
        XCTAssertTrue(retro.waitForExistence(timeout: 5))
        XCTAssertEqual(automatic.value as? String, "Selected")
        light.tap()
        XCTAssertEqual(light.value as? String, "Selected")
        XCTAssertEqual(automatic.value as? String, "Not selected")

        app.navigationBars.buttons.element(boundBy: 0).tap()
        checkTabSelections(in: app, theme: "light")
        settings.tap()
        midnight.tap()
        XCTAssertEqual(midnight.value as? String, "Selected")
        retro.tap()
        XCTAssertTrue(app.navigationBars["Settings"].exists)
        XCTAssertEqual(retro.value as? String, "Selected")
        XCTAssertEqual(midnight.value as? String, "Not selected")

        app.navigationBars.buttons.element(boundBy: 0).tap()
        XCTAssertTrue(app.buttons["circleSwitcher"].waitForExistence(timeout: 5))
        checkTabSelections(in: app, theme: "retroWeb")
        app.tabBars.buttons["Discover"].tap()
        XCTAssertTrue(app.staticTexts["SAMPLE FILMS"].waitForExistence(timeout: 5))

        app.terminate()
        app.launchArguments.append("-ui-testing-preserve-appearance")
        app.launch()
        XCTAssertTrue(settings.waitForExistence(timeout: 10))
        settings.tap()
        XCTAssertTrue(retro.waitForExistence(timeout: 5))
        XCTAssertEqual(retro.value as? String, "Selected")
        midnight.tap()
        XCTAssertEqual(midnight.value as? String, "Selected")
        automatic.tap()
        XCTAssertEqual(automatic.value as? String, "Selected")
    }

    func testToolbarWishlistAddOffersExplicitCrewShare() {
        let app = XCUIApplication()
        app.launchArguments = ["-ui-testing", "-ui-testing-demo"]
        app.launch()
        app.tabBars.buttons["Discover"].tap()
        let arrival = app.buttons[DemoTideglassFixture.buttonIdentifier]
        XCTAssertTrue(arrival.waitForExistence(timeout: 10))
        arrival.tap()
        let save = app.buttons["toggleWishlist"]
        XCTAssertTrue(save.waitForExistence(timeout: 5))
        save.tap()
        let share = app.buttons.matching(identifier: "shareNewWishlistMovie").firstMatch
        XCTAssertTrue(share.waitForExistence(timeout: 5))
        XCTAssertEqual(share.label, "Share with Movie Night Crew")
        share.tap()
        let state = app.staticTexts["wishlistShareState-demo-movie-night-crew"]
        reveal(state, in: app)
        let shared = XCTNSPredicateExpectation(predicate: NSPredicate(format: "label CONTAINS %@", "Shared with Movie Night Crew"),
                                               object: state)
        XCTAssertEqual(XCTWaiter.wait(for: [shared], timeout: 5), .completed)
        XCTAssertTrue(app.staticTexts["wishlistShareState-demo-family"].label.contains("Not shared"))
        // Removing never prompts, and re-adding while still shared does not prompt again.
        save.tap()
        XCTAssertFalse(share.waitForExistence(timeout: 1))
        save.tap()
        XCTAssertFalse(share.waitForExistence(timeout: 1))
        XCTAssertEqual(save.label, "Remove from wishlist")
    }

    func testCircleWishlistPrivateSaveExplicitShareAndRemove() {
        let app = XCUIApplication()
        app.launchArguments = ["-ui-testing", "-ui-testing-demo"]
        app.launch()
        let sections = app.segmentedControls["circleSection"]
        XCTAssertTrue(sections.waitForExistence(timeout: 10))
        sections.buttons["Wishlist"].tap()
        let arrival = app.buttons["circle-wishlist-movie-329865"]
        XCTAssertTrue(arrival.waitForExistence(timeout: 5))
        XCTAssertTrue(arrival.label.contains("Sam"))
        XCTAssertTrue(arrival.label.contains("Priya"))
        XCTAssertTrue(arrival.label.contains("Jordan"))
        let seen = app.staticTexts["crew-viewed-329865"]
        XCTAssertTrue(seen.waitForExistence(timeout: 5))
        XCTAssertTrue(seen.label.contains("Seen by 3 crew members"))
        XCTAssertTrue(seen.label.contains("You"))
        XCTAssertTrue(seen.label.contains("Sam"))
        XCTAssertTrue(seen.label.contains("Priya"))
        arrival.tap()
        app.buttons["toggleWishlist"].tap()
        keepNewWishlistMoviePrivate(in: app)
        XCTAssertEqual(app.buttons["toggleWishlist"].label, "Remove from wishlist")
        let state = app.staticTexts["wishlistShareState-demo-movie-night-crew"]
        reveal(state, in: app)
        XCTAssertTrue(state.label.contains("Not shared with Movie Night Crew"))
        let share = app.switches["toggleCircleWishlist-demo-movie-night-crew"]
        reveal(share, in: app)
        XCTAssertTrue(share.label.contains("Movie Night Crew"))
        share.tap()
        let shared = XCTNSPredicateExpectation(predicate: NSPredicate(format: "label CONTAINS %@", "Shared with Movie Night Crew"),
                                               object: state)
        XCTAssertEqual(XCTWaiter.wait(for: [shared], timeout: 5), .completed)
        share.tap()
        let removed = XCTNSPredicateExpectation(predicate: NSPredicate(format: "label CONTAINS %@", "Not shared with Movie Night Crew"), object: state)
        XCTAssertEqual(XCTWaiter.wait(for: [removed], timeout: 5), .completed)
        XCTAssertEqual(app.buttons["toggleWishlist"].label, "Remove from wishlist")
    }

    func testCircleWishlistExactEmptyCopy() {
        let app = XCUIApplication()
        app.launchArguments = ["-ui-testing", "-ui-testing-demo", "-ui-testing-wishlist-empty"]
        app.launch()
        let sections = app.segmentedControls["circleSection"]
        XCTAssertTrue(sections.waitForExistence(timeout: 10))
        sections.buttons["Wishlist"].tap()
        XCTAssertEqual(app.staticTexts["circleWishlistEmpty"].label,
                       "Nothing shared yet. Your wishlist stays private until you share a movie.")
        sections.buttons["Watched"].tap()
        XCTAssertFalse(app.staticTexts["circleWishlistEmpty"].exists)
    }

    func testWishlistCachedOfflineAndPendingRemainExplicitAtLargeText() {
        let app = XCUIApplication()
        app.launchArguments = ["-ui-testing", "-ui-testing-demo", "-ui-testing-wishlist-pending",
                               "-ui-testing-wishlist-offline", "-UIPreferredContentSizeCategoryName",
                               "UICTContentSizeCategoryAccessibilityXXXL"]
        app.launch()
        let sections = app.segmentedControls["circleSection"]
        XCTAssertTrue(sections.waitForExistence(timeout: 10))
        sections.buttons["Wishlist"].tap()
        XCTAssertTrue(app.descendants(matching: .any)["wishlistCachedOffline"].label.contains("Cached"))
        let status = app.descendants(matching: .any)["wishlistStatus-329865"]
        reveal(status, in: app)
        XCTAssertEqual(status.label, "Waiting to share")
        let movie = app.buttons["circle-wishlist-movie-329865"]
        XCTAssertTrue(movie.label.contains("Jordan"))
        XCTAssertGreaterThanOrEqual(movie.frame.height, 44)
    }

    func testFailedWishlistActionHasAccessibleRetry() {
        let app = XCUIApplication()
        app.launchArguments = ["-ui-testing", "-ui-testing-demo", "-ui-testing-wishlist-failed"]
        app.launch()
        let sections = app.segmentedControls["circleSection"]
        XCTAssertTrue(sections.waitForExistence(timeout: 10))
        sections.buttons["Wishlist"].tap()
        let retry = app.buttons["retryWishlist-329865"]
        reveal(retry, in: app)
        XCTAssertTrue(retry.exists)
        XCTAssertGreaterThanOrEqual(retry.frame.height, 44)
        retry.tap()
        XCTAssertTrue(retry.waitForNonExistence(timeout: 5))
    }

    func testOnboardingAndRecoveryConsent() {
        let app = XCUIApplication()
        app.launchArguments = ["-ui-testing"]
        app.launch()
        XCTAssertTrue(app.staticTexts["welcomeTitle"].waitForExistence(timeout: 10))
        XCTAssertEqual(app.buttons["createIdentity"].label, "Start My Log")
        app.buttons["recoverIdentity"].tap()
        XCTAssertTrue(app.secureTextFields["recoveryCodeInput"].waitForExistence(timeout: 3))
        XCTAssertFalse(app.buttons["submitRecovery"].isEnabled)
        let warning = app.staticTexts["recoveryCredentialWarning"]
        XCTAssertTrue(warning.exists)
        XCTAssertTrue(warning.label.contains("Other devices using it will no longer be able to sync"))
        XCTAssertTrue(warning.label.contains("The code you import will stop working immediately"))
        app.secureTextFields["recoveryCodeInput"].tap()
        app.secureTextFields["recoveryCodeInput"].typeText("test-recovery-code")
        XCTAssertFalse(app.buttons["submitRecovery"].isEnabled)
        app.swipeUp()
        app.switches["recoveryConsent"].tap()
        XCTAssertTrue(app.buttons["submitRecovery"].isEnabled)
        app.buttons["Cancel"].tap()
        XCTAssertTrue(app.buttons["createIdentity"].exists)
    }

    func testRevealedRecoveryCodeHasCopyAction() {
        let app = XCUIApplication()
        app.launchArguments = ["-ui-testing", "-ui-testing-recovery-code"]
        app.launch()
        let reveal = app.buttons["revealRecoveryCode"]
        XCTAssertTrue(reveal.waitForExistence(timeout: 10))
        XCTAssertFalse(app.buttons["copyRecoveryCode"].exists)
        XCTAssertFalse(app.buttons["saveRecoveryCodeToPasswords"].exists)
        reveal.tap()
        let copy = app.buttons["copyRecoveryCode"]
        XCTAssertTrue(copy.waitForExistence(timeout: 3))
        XCTAssertEqual(copy.label, "Copy recovery code")
        if #available(iOS 26.2, *) {
            let save = app.buttons["saveRecoveryCodeToPasswords"]
            XCTAssertTrue(save.exists)
            save.tap()
            let result = app.staticTexts["recoveryCodeSaveResult"]
            XCTAssertTrue(result.waitForExistence(timeout: 3))
            XCTAssertEqual(result.label, "Password manager saving is disabled during UI tests.")
        }
        copy.tap()
        XCTAssertTrue(app.staticTexts["recoveryCodeCopied"].waitForExistence(timeout: 3))
    }

    func testInviteWaitsForRecoveryAcknowledgmentAndPrefillsJoin() {
        let app = XCUIApplication()
        app.launchArguments = ["-ui-testing", "-ui-testing-diary", "-ui-testing-recovery-code",
                               "-ui-testing-pending-circle-invite"]
        app.launch()
        let reveal = app.buttons["revealRecoveryCode"]
        XCTAssertTrue(reveal.waitForExistence(timeout: 10))
        XCTAssertFalse(app.textFields["circleInviteCode"].exists)
        app.switches["I saved my code somewhere safe"].tap()
        app.buttons["Continue to TheaterLog"].tap()
        let code = app.textFields["circleInviteCode"]
        XCTAssertTrue(code.waitForExistence(timeout: 10))
        XCTAssertEqual(code.value as? String, "ABCDEFGH")
        XCTAssertFalse(app.buttons["Join circle"].isEnabled)
    }

    func testInviteAtCircleLimitExplainsWhyItCannotOpen() {
        let app = XCUIApplication()
        app.launchArguments = ["-ui-testing", "-ui-testing-circle-limit", "-ui-testing-pending-circle-invite"]
        app.launch()
        let guidance = app.alerts.staticTexts["You can own or join up to five circles in total. Leave or delete a circle to add another."]
        XCTAssertTrue(guidance.waitForExistence(timeout: 10))
        XCTAssertFalse(app.textFields["circleInviteCode"].exists)
        app.alerts.buttons["OK"].tap()
        XCTAssertFalse(app.textFields["circleInviteCode"].exists)
    }

    func testInviteWithLegacyCircleExplainsServerLimit() {
        let app = XCUIApplication()
        app.launchArguments = ["-ui-testing", "-ui-testing-invite", "-ui-testing-pending-circle-invite"]
        app.launch()
        let guidance = app.alerts.staticTexts["This server supports one circle. Update the server to add another."]
        XCTAssertTrue(guidance.waitForExistence(timeout: 10))
        XCTAssertFalse(app.textFields["circleInviteCode"].exists)
    }

    func testSettingsExplainsWhenNoRecoveryCodeWasSaved() {
        let app = XCUIApplication()
        app.launchArguments = ["-ui-testing", "-ui-testing-diary"]
        app.launch()
        let settings = app.buttons["openSettings"]
        XCTAssertTrue(settings.waitForExistence(timeout: 10))
        settings.tap()
        let showCode = app.buttons["showRecoveryCode"]
        reveal(showCode, in: app)
        showCode.tap()
        let alert = app.alerts["Recovery code unavailable"]
        XCTAssertTrue(alert.waitForExistence(timeout: 5))
        XCTAssertTrue(alert.staticTexts.containing(NSPredicate(format: "label CONTAINS %@", "password manager")).firstMatch.exists)
        XCTAssertFalse(app.buttons["revealRecoveryCode"].exists)
    }

    func testSwitchingCirclesKeepsWishlistSectionAndDoesNotMoveShares() {
        let app = XCUIApplication()
        app.launchArguments = ["-ui-testing", "-ui-testing-demo"]
        app.launch()
        let switcher = app.buttons["circleSwitcher"]
        XCTAssertTrue(switcher.waitForExistence(timeout: 10))
        app.segmentedControls["circleSection"].buttons["Wishlist"].tap()
        let arrival = app.buttons["circle-wishlist-movie-329865"]
        XCTAssertTrue(arrival.waitForExistence(timeout: 5))
        switcher.tap()
        app.buttons["Family"].tap()
        XCTAssertTrue(app.buttons["circle-wishlist-movie-105"].waitForExistence(timeout: 5))
        XCTAssertFalse(arrival.exists)
        switcher.tap()
        app.buttons["Movie Night Crew"].tap()
        XCTAssertTrue(arrival.waitForExistence(timeout: 5))
    }

    private func openInviteDetails(in app: XCUIApplication) {
        let manage = app.buttons["manageCircles"]
        XCTAssertTrue(manage.waitForExistence(timeout: 5))
        manage.tap()
        let details = app.buttons["circleDetails-demo-movie-night-crew"]
        XCTAssertTrue(details.waitForExistence(timeout: 5))
        details.tap()
    }

    func testOwnerCanCopyInviteCodeAtLargeTextSize() {
        let app = XCUIApplication()
        app.launchArguments = ["-ui-testing", "-ui-testing-invite", "-UIPreferredContentSizeCategoryName",
                               "UICTContentSizeCategoryAccessibilityXXXL"]
        app.launch()
        let settings = app.buttons["openSettings"]
        XCTAssertTrue(settings.waitForExistence(timeout: 10))
        settings.tap()
        openInviteDetails(in: app)
        let copy = app.buttons["copyInviteCode"]
        reveal(copy, in: app)
        XCTAssertTrue(copy.isHittable)
        XCTAssertEqual(copy.label, "Copy invite code")
        XCTAssertGreaterThanOrEqual(copy.frame.width, 44)
        XCTAssertGreaterThanOrEqual(copy.frame.height, 44)
        copy.tap()
        XCTAssertTrue(app.staticTexts["inviteCodeCopied"].waitForExistence(timeout: 3))
        let share = app.buttons["Share invite link"]
        reveal(share, in: app)
        XCTAssertTrue(share.isHittable)
    }

    func testCopyInviteIsHiddenForDisabledInvitesAndMembers() {
        for fixture in ["-ui-testing-invite-disabled", "-ui-testing-invite-member"] {
            let app = XCUIApplication()
            app.launchArguments = ["-ui-testing", "-ui-testing-invite", fixture]
            app.launch()
            let settings = app.buttons["openSettings"]
            XCTAssertTrue(settings.waitForExistence(timeout: 10))
            settings.tap()
            XCTAssertTrue(app.navigationBars["Settings"].waitForExistence(timeout: 5))
            openInviteDetails(in: app)
            XCTAssertFalse(app.buttons["copyInviteCode"].exists)
            app.terminate()
        }
    }

    func testRevokedCredentialPopupOpensSettingsWithoutCoveringToolbar() {
        let app = XCUIApplication()
        app.launchArguments = ["-ui-testing", "-ui-testing-diary", "-ui-testing-revoked"]
        app.launch()
        let alert = app.alerts["Credential revoked"]
        XCTAssertTrue(alert.waitForExistence(timeout: 10))
        alert.buttons["Open Settings"].tap()
        XCTAssertTrue(app.navigationBars["Settings"].waitForExistence(timeout: 5))
        let recover = app.buttons["Recover or switch identity"]
        reveal(recover, in: app)
        XCTAssertTrue(recover.isHittable)
        recover.tap()
        XCTAssertTrue(app.secureTextFields["recoveryCodeInput"].waitForExistence(timeout: 3))
        app.buttons["Cancel"].tap()
        app.navigationBars.buttons["Your circle"].tap()
        let settingsButton = app.buttons["openSettings"]
        XCTAssertTrue(settingsButton.waitForExistence(timeout: 5))
        XCTAssertTrue(settingsButton.isHittable)
        settingsButton.tap()
        XCTAssertTrue(app.navigationBars["Settings"].waitForExistence(timeout: 5))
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
        XCTAssertFalse(app.tabBars.buttons["Settings"].exists)
        XCTAssertFalse(app.tabBars.buttons["Log"].exists)
        app.buttons["openSettings"].tap()
        XCTAssertTrue(app.buttons["Reset demo data"].waitForExistence(timeout: 5))
        app.navigationBars.buttons["Your circle"].tap()
        openLogMovie(in: app)
        XCTAssertTrue(app.staticTexts["Nothing on your radar yet"].waitForExistence(timeout: 5))
        app.tabBars.buttons["Discover"].tap()
        let movie = app.buttons.matching(NSPredicate(format: "identifier BEGINSWITH %@", "movie-")).firstMatch
        XCTAssertTrue(movie.waitForExistence(timeout: 5))
        movie.tap()
        let wishlistButton = app.buttons["toggleWishlist"]
        XCTAssertTrue(wishlistButton.waitForExistence(timeout: 5))
        wishlistButton.tap()
        keepNewWishlistMoviePrivate(in: app)
        XCTAssertEqual(wishlistButton.label, "Remove from wishlist")
        app.buttons["logVisit"].tap()
        let locationMode = app.segmentedControls["viewingLocationMode"]
        XCTAssertTrue(locationMode.waitForExistence(timeout: 5))
        let location = app.textFields["visitLocation"]
        XCTAssertTrue(location.waitForExistence(timeout: 5))
        XCTAssertEqual(location.value as? String, "Cinema")
        locationMode.buttons["At home"].tap()
        let homeDetail = app.textFields["visitHomeDetail"]
        XCTAssertTrue(homeDetail.waitForExistence(timeout: 3))
        XCTAssertFalse(location.exists)
        locationMode.buttons["At cinema"].tap()
        XCTAssertTrue(location.isEnabled)
        XCTAssertEqual(location.value as? String, "Cinema")
        locationMode.buttons["At home"].tap()
        app.buttons["reaction-amazing"].tap()
        app.buttons["saveVisit"].tap()
        XCTAssertFalse(app.alerts["TheaterLog"].exists)
    }

    func testAtHomeDetailCanBePickedTypedReopenedAndCleared() {
        let app = XCUIApplication()
        app.launchArguments = ["-ui-testing", "-ui-testing-diary"]
        app.launch()
        app.tabBars.buttons["My Log"].tap()
        let entry = app.buttons["diary-entry-00000000-0000-0000-0000-000000000042"]
        entry.tap()

        let locationMode = app.segmentedControls["viewingLocationMode"]
        let homeDetail = app.textFields["visitHomeDetail"]
        let save = app.buttons["saveVisit"]
        reveal(locationMode, in: app)
        XCTAssertFalse(homeDetail.exists)
        let venue = app.textFields["visitLocation"]
        venue.tap()
        let done = app.buttons["dismissKeyboard"]
        XCTAssertTrue(done.waitForExistence(timeout: 3))
        XCTAssertEqual(app.buttons.matching(identifier: "dismissKeyboard").count, 1)
        done.tap()
        XCTAssertTrue(app.keyboards.firstMatch.waitForNonExistence(timeout: 3))
        locationMode.buttons["At home"].tap()
        reveal(homeDetail, in: app)
        for choice in ["TV", "Blu-ray/DVD", "Netflix", "Hulu", "Disney+", "Apple TV+"] {
            let chip = app.buttons["homeSuggestion-\(choice)"]
            XCTAssertTrue(chip.exists)
            XCTAssertFalse(chip.isSelected)
        }
        app.buttons["homeSuggestion-Apple TV+"].tap()
        XCTAssertEqual(homeDetail.value as? String, "Apple TV+")
        XCTAssertTrue(app.buttons["homeSuggestion-Apple TV+"].isSelected)
        locationMode.buttons["At cinema"].tap()
        XCTAssertEqual(app.textFields["visitLocation"].value as? String, "Test Cinema")
        locationMode.buttons["At home"].tap()
        XCTAssertEqual(homeDetail.value as? String, "Apple TV+")
        save.tap()
        XCTAssertTrue(save.waitForNonExistence(timeout: 5))

        entry.tap()
        reveal(homeDetail, in: app)
        XCTAssertTrue(locationMode.buttons["At home"].isSelected)
        XCTAssertEqual(homeDetail.value as? String, "Apple TV+")
        homeDetail.tap()
        homeDetail.typeText(String(repeating: XCUIKeyboardKey.delete.rawValue, count: 9) + "Projector")
        XCTAssertFalse(app.buttons["homeSuggestion-Apple TV+"].isSelected)
        app.buttons["dismissKeyboard"].tap()
        save.tap()
        XCTAssertTrue(save.waitForNonExistence(timeout: 5))

        entry.tap()
        reveal(homeDetail, in: app)
        XCTAssertTrue(locationMode.buttons["At home"].isSelected)
        XCTAssertEqual(homeDetail.value as? String, "Projector")
    }

    func testVisitCharacterLimitsAreVisibleAndRecoverWhenShortened() {
        let app = XCUIApplication()
        app.launchArguments = ["-ui-testing", "-ui-testing-diary"]
        app.launch()
        openLogMovie(in: app)
        app.buttons["log-movie-42"].tap()
        app.buttons["logVisit"].tap()

        let venue = app.textFields["visitLocation"]
        XCTAssertTrue(venue.waitForExistence(timeout: 5))
        let review = app.descendants(matching: .any)["visitReview"]
        XCTAssertTrue(review.waitForExistence(timeout: 5))
        let save = app.buttons["saveVisit"]
        let venueLimit = app.staticTexts["visitLocationLimit"]
        let reviewLimit = app.staticTexts["visitReviewLimit"]

        reveal(venue, in: app)
        venue.doubleTap()
        venue.typeText(String(repeating: "v", count: 200))
        XCTAssertEqual(venueLimit.label, "200 / 200 characters")
        XCTAssertTrue(save.isEnabled)
        venue.typeText("v")
        XCTAssertEqual(venueLimit.label, "Venue exceeds the 200-character limit. Shorten it to enable Save.")
        XCTAssertFalse(save.isEnabled)
        venue.typeText(XCUIKeyboardKey.delete.rawValue)
        XCTAssertEqual(venueLimit.label, "200 / 200 characters")
        XCTAssertTrue(save.isEnabled)

        reveal(review, in: app)
        review.tap()
        review.typeText(String(repeating: "r", count: 4_000))
        XCTAssertEqual(reviewLimit.label, "4,000 / 4,000 characters")
        XCTAssertTrue(save.isEnabled)
        review.typeText("r")
        XCTAssertEqual(reviewLimit.label, "Review exceeds the 4,000-character limit. Shorten it to enable Save.")
        XCTAssertFalse(save.isEnabled)
        review.typeText(XCUIKeyboardKey.delete.rawValue)
        XCTAssertEqual(reviewLimit.label, "4,000 / 4,000 characters")
        XCTAssertTrue(save.isEnabled)
        save.tap()
        XCTAssertTrue(save.waitForNonExistence(timeout: 10))
    }

    func testExistingVisitEditorShowsCharacterCountsForSavedValues() {
        let app = XCUIApplication()
        app.launchArguments = ["-ui-testing", "-ui-testing-diary"]
        app.launch()
        app.tabBars.buttons["My Log"].tap()
        app.buttons["diary-entry-00000000-0000-0000-0000-000000000042"].tap()

        let reviewLimit = app.staticTexts["visitReviewLimit"]
        reveal(reviewLimit, in: app)
        XCTAssertEqual(app.staticTexts["visitLocationLimit"].label, "11 / 200 characters")
        XCTAssertEqual(reviewLimit.label, "14 / 4,000 characters")
        XCTAssertTrue(app.buttons["saveVisit"].isEnabled)
    }

    func testLogWishlistShowsOtherCrewViewersAtLargeText() {
        let app = XCUIApplication()
        app.launchArguments = ["-ui-testing", "-ui-testing-demo", "-UIPreferredContentSizeCategoryName",
                               "UICTContentSizeCategoryAccessibilityXXXL"]
        app.launch()
        app.tabBars.buttons["Discover"].tap()
        let arrival = app.buttons[DemoTideglassFixture.buttonIdentifier]
        XCTAssertTrue(arrival.waitForExistence(timeout: 10))
        reveal(arrival, in: app)
        arrival.tap()
        let save = app.buttons["toggleWishlist"]
        XCTAssertTrue(save.waitForExistence(timeout: 5))
        save.tap()
        keepNewWishlistMoviePrivate(in: app)
        openLogMovie(in: app)
        let saved = app.buttons["log-movie-329865"]
        XCTAssertTrue(saved.waitForExistence(timeout: 5))
        reveal(saved, in: app)
        let viewers = XCTNSPredicateExpectation(
            predicate: NSPredicate(format: "label CONTAINS %@", "Seen by 2 crew members: Sam, Priya"), object: saved)
        XCTAssertEqual(XCTWaiter.wait(for: [viewers], timeout: 5), .completed)
        XCTAssertGreaterThanOrEqual(saved.frame.height, 44)
        saved.tap()
        XCTAssertTrue(app.buttons["logVisit"].waitForExistence(timeout: 5))
    }

    func testLogWishlistDoesNotClaimUnseenWhenCrewDataIsUnavailableOffline() {
        let app = XCUIApplication()
        app.launchArguments = ["-ui-testing", "-ui-testing-demo", "-ui-testing-wishlist-offline"]
        app.launch()
        app.tabBars.buttons["Discover"].tap()
        let arrival = app.buttons[DemoTideglassFixture.buttonIdentifier]
        XCTAssertTrue(arrival.waitForExistence(timeout: 10))
        arrival.tap()
        let save = app.buttons["toggleWishlist"]
        XCTAssertTrue(save.waitForExistence(timeout: 5))
        save.tap()
        keepNewWishlistMoviePrivate(in: app)
        openLogMovie(in: app)
        let saved = app.buttons["log-movie-329865"]
        XCTAssertTrue(saved.waitForExistence(timeout: 5))
        XCTAssertTrue(saved.label.contains("Crew viewing status unavailable offline"))
        XCTAssertFalse(saved.label.contains("Seen by"))
        XCTAssertFalse(app.alerts["TheaterLog"].exists)
    }

    func testFavoritesListShowsFavoritedMoviesAndOpensDetails() {
        let app = XCUIApplication()
        app.launchArguments = ["-ui-testing", "-ui-testing-demo"]
        app.launch()
        app.tabBars.buttons["My Log"].tap()
        let open = app.buttons["openFavorites"]
        XCTAssertTrue(open.waitForExistence(timeout: 10))
        open.tap()
        let arrival = app.buttons["favorite-movie-329865"]
        XCTAssertTrue(arrival.waitForExistence(timeout: 5))
        arrival.tap()
        let favorite = app.buttons["toggleFavorite"]
        XCTAssertTrue(favorite.waitForExistence(timeout: 5))
        XCTAssertEqual(favorite.label, "Remove from Favorites")
        XCTAssertTrue(app.navigationBars["Tideglass"].waitForExistence(timeout: 5))

        let favoritesReappeared = XCTNSPredicateExpectation(
            predicate: NSPredicate(format: "exists == true"), object: app.navigationBars["Favorites"])
        favoritesReappeared.isInverted = true
        XCTAssertEqual(XCTWaiter.wait(for: [favoritesReappeared], timeout: 2), .completed)
        XCTAssertTrue(favorite.isHittable)

        app.navigationBars.buttons.element(boundBy: 0).tap()
        XCTAssertTrue(app.navigationBars["Favorites"].waitForExistence(timeout: 5))
        XCTAssertTrue(arrival.waitForExistence(timeout: 5))
        app.navigationBars.buttons.element(boundBy: 0).tap()
        XCTAssertTrue(app.navigationBars["My Log"].waitForExistence(timeout: 5))
        XCTAssertTrue(open.waitForExistence(timeout: 5))
    }

    func testCrewReviewCanExpandOnMovieDetails() {
        let app = XCUIApplication()
        app.launchArguments = ["-ui-testing", "-ui-testing-demo"]
        app.launch()
        app.tabBars.buttons["Discover"].tap()
        app.buttons[DemoTideglassFixture.buttonIdentifier].tap()

        let expandButton = app.buttons["expand-review-demo-sam-arrival"]
        XCTAssertTrue(expandButton.waitForExistence(timeout: 10))
        XCTAssertFalse(app.buttons["expand-review-demo-alex-arrival-rewatch"].exists)
        XCTAssertEqual(expandButton.label, "Read full review")
        reveal(expandButton, in: app)
        expandButton.tap()
        XCTAssertEqual(expandButton.label, "Show less")
        expandButton.tap()
        XCTAssertEqual(expandButton.label, "Read full review")
    }

    func testCircleFeedReviewExpandsInPlace() {
        let app = XCUIApplication()
        app.launchArguments = ["-ui-testing", "-ui-testing-demo"]
        app.launch()

        let expandButton = app.buttons["expand-review-demo-sam-arrival"]
        XCTAssertTrue(expandButton.waitForExistence(timeout: 10))
        reveal(expandButton, in: app)
        XCTAssertEqual(expandButton.label, "Read full review")
        expandButton.tap()
        XCTAssertEqual(expandButton.label, "Show less")
        XCTAssertFalse(app.navigationBars["Tideglass"].exists)
    }

    func testDiaryYearInReviewPlaysStoryCards() {
        let app = XCUIApplication()
        app.launchArguments = ["-ui-testing", "-ui-testing-demo"]
        app.launch()
        app.tabBars.buttons["My Log"].tap()

        let open = app.buttons["openDiaryWrapped"]
        XCTAssertTrue(open.waitForExistence(timeout: 10))
        open.tap()
        let next = app.buttons["wrappedNext"]
        XCTAssertTrue(next.waitForExistence(timeout: 5))
        XCTAssertFalse(app.buttons["wrappedPrevious"].isEnabled)
        next.tap()
        XCTAssertTrue(app.buttons["wrappedPrevious"].isEnabled)
        app.buttons["closeWrapped"].tap()
        XCTAssertTrue(open.waitForExistence(timeout: 5))
    }

    func testCircleWrappedOffersPreviousOrRefreshWhenReopened() {
        let app = XCUIApplication()
        app.launchArguments = ["-ui-testing", "-ui-testing-demo"]
        app.launch()
        app.tabBars.buttons["Circle"].tap()

        func openWrapped() {
            let switcher = app.buttons["circleSwitcher"]
            XCTAssertTrue(switcher.waitForExistence(timeout: 10))
            switcher.tap()
            let open = app.buttons["circleYearInReview"]
            XCTAssertTrue(open.waitForExistence(timeout: 5))
            open.tap()
        }

        openWrapped()
        XCTAssertTrue(app.buttons["wrappedNext"].waitForExistence(timeout: 5))
        XCTAssertFalse(app.buttons["useCachedWrapped"].exists)
        app.buttons["closeWrapped"].tap()

        openWrapped()
        let previous = app.buttons["useCachedWrapped"]
        XCTAssertTrue(previous.waitForExistence(timeout: 5))
        previous.tap()
        XCTAssertTrue(app.buttons["wrappedNext"].waitForExistence(timeout: 5))
        app.buttons["closeWrapped"].tap()

        openWrapped()
        let refresh = app.buttons["refreshWrapped"]
        XCTAssertTrue(refresh.waitForExistence(timeout: 5))
        refresh.tap()
        XCTAssertTrue(app.buttons["wrappedNext"].waitForExistence(timeout: 5))
    }

    func testMovieDetailsShowsFullReleaseDate() {
        let app = XCUIApplication()
        app.launchArguments = ["-ui-testing", "-ui-testing-demo", "-AppleLanguages", "(en)", "-AppleLocale", "en_US"]
        app.launch()
        app.tabBars.buttons["Discover"].tap()
        app.buttons[DemoTideglassFixture.buttonIdentifier].tap()

        let releaseDate = app.descendants(matching: .any)["movieReleaseDate"]
        XCTAssertTrue(releaseDate.waitForExistence(timeout: 10))
        XCTAssertFalse(app.buttons["movie-details-disclosure"].exists)
        XCTAssertEqual(releaseDate.label, "Release date: \(DemoTideglassFixture.releaseDate)")
        XCTAssertEqual(app.descendants(matching: .any)["movieRuntime"].label, "Runtime: \(DemoTideglassFixture.runtime)")
        XCTAssertEqual(app.descendants(matching: .any)["movieGenres"].label, "Genres: \(DemoTideglassFixture.genres)")
    }

    func testExtendedDetailsRemainCollapsedUntilRequested() {
        let app = XCUIApplication()
        app.launchArguments = ["-ui-testing", "-ui-testing-demo", "-AppleLanguages", "(en)", "-AppleLocale", "en_US"]
        app.launch()
        app.tabBars.buttons["Discover"].tap()
        app.buttons[DemoTideglassFixture.buttonIdentifier].tap()
        let disclosure = app.buttons["extendedDetailsDisclosure"]
        for _ in 0..<4 where !disclosure.isHittable { app.swipeUp() }
        XCTAssertTrue(disclosure.waitForExistence(timeout: 5))
        XCTAssertFalse(app.staticTexts["Sample actor"].exists)
        disclosure.tap()
        XCTAssertTrue(app.staticTexts["Sample actor"].waitForExistence(timeout: 5))
        disclosure.tap()
        XCTAssertTrue(app.staticTexts["Sample actor"].waitForNonExistence(timeout: 5))
    }

    func testDiscoverSwitchesBetweenUpcomingSearchesAndCircleMatches() {
        let app = XCUIApplication()
        app.launchArguments = ["-ui-testing", "-ui-testing-demo"]
        app.launch()
        app.tabBars.buttons["Discover"].tap()
        let sections = app.segmentedControls["discoverSection"]
        XCTAssertTrue(sections.waitForExistence(timeout: 5))
        XCTAssertTrue(app.buttons["movie-329865"].waitForExistence(timeout: 5))
        sections.buttons["Searches"].tap()
        XCTAssertTrue(app.staticTexts["No recent searches"].waitForExistence(timeout: 5))
        XCTAssertFalse(app.buttons["movie-329865"].exists)
        // The demo circle rated Winter Platform 5 stars; Tideglass is hidden because the demo diary already logs it.
        sections.buttons["Circle Matches"].tap()
        XCTAssertTrue(app.buttons["movie-496243"].waitForExistence(timeout: 5))
        XCTAssertFalse(app.buttons["movie-329865"].exists)
        sections.buttons["Upcoming"].tap()
        XCTAssertTrue(app.buttons["movie-329865"].waitForExistence(timeout: 5))
    }

    func testDiscoverSearchIsAvailableWithoutPullingDown() {
        let app = XCUIApplication()
        app.launchArguments = ["-ui-testing", "-ui-testing-demo"]
        app.launch()
        app.tabBars.buttons["Discover"].tap()

        let search = app.searchFields["Search movies"]
        XCTAssertTrue(search.waitForExistence(timeout: 5))
        XCTAssertTrue(search.isHittable)
        app.swipeUp()
        XCTAssertTrue(search.isHittable)
        search.tap()
        search.typeText("Tideglass")
        XCTAssertTrue(app.buttons[DemoTideglassFixture.buttonIdentifier].waitForExistence(timeout: 5))
    }

    func testLogEditAndDeleteIsolatedDiaryVisits() {
        let app = XCUIApplication()
        app.launchArguments = ["-ui-testing", "-ui-testing-diary"]
        app.launch()
        openLogMovie(in: app)
        XCTAssertTrue(app.buttons["log-movie-42"].waitForExistence(timeout: 5))
        app.buttons["log-movie-42"].tap()
        app.buttons["logVisit"].tap()
        app.buttons["reaction-amazing"].tap()
        app.buttons["saveVisit"].tap()
        let sheetDismissed = XCTNSPredicateExpectation(
            predicate: NSPredicate(format: "exists == false"), object: app.buttons["saveVisit"])
        XCTAssertEqual(XCTWaiter.wait(for: [sheetDismissed], timeout: 15), .completed)
        XCTAssertTrue(app.tabBars.buttons["My Log"].waitForExistence(timeout: 5))
        returnToMyLog(in: app)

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
        XCTAssertTrue(deleteAction.waitForExistence(timeout: 10))
        deleteAction.tap()
        let confirmDelete = app.buttons["Delete visit"]
        XCTAssertTrue(confirmDelete.waitForExistence(timeout: 5))
        confirmDelete.tap()
        let oneEntry = XCTNSPredicateExpectation(predicate: NSPredicate(format: "count == 1"), object: entries)
        XCTAssertEqual(XCTWaiter.wait(for: [oneEntry], timeout: 15), .completed)
        XCTAssertFalse(original.exists)
    }

    func testDiaryYearHeadingUsesSingularCounts() {
        let app = XCUIApplication()
        app.launchArguments = ["-ui-testing", "-ui-testing-diary"]
        app.launch()
        app.tabBars.buttons["My Log"].tap()
        XCTAssertTrue(app.staticTexts["2025 · 1 visit · 1 film"].waitForExistence(timeout: 10))
    }

    func testCircleSubtitleUsesPluralPeople() {
        let app = XCUIApplication()
        app.launchArguments = ["-ui-testing", "-ui-testing-demo"]
        app.launch()
        XCTAssertTrue(app.staticTexts["4 people · a shared love of the big screen"].waitForExistence(timeout: 10))
    }

    func testDiarySortMenuChangesOrderAndSurvivesTabSwitch() {
        let app = XCUIApplication()
        app.launchArguments = ["-ui-testing", "-ui-testing-demo"]
        app.launch()
        app.tabBars.buttons["My Log"].tap()
        let sort = app.buttons["sortDiary"]
        XCTAssertTrue(sort.waitForExistence(timeout: 10))
        let entries = app.buttons.matching(NSPredicate(format: "identifier BEGINSWITH %@", "diary-entry-"))
        let newest = entries.firstMatch.identifier
        XCTAssertFalse(newest.isEmpty)

        sort.tap()
        app.buttons["Date seen: oldest first"].tap()
        XCTAssertEqual(sort.value as? String, "Date seen: oldest first")
        XCTAssertNotEqual(entries.firstMatch.identifier, newest)
        sort.tap()
        app.buttons["Rating: lowest first"].tap()
        XCTAssertEqual(sort.value as? String, "Rating: lowest first")
        app.tabBars.buttons["Discover"].tap()
        app.tabBars.buttons["My Log"].tap()
        XCTAssertEqual(sort.value as? String, "Rating: lowest first")
        sort.tap()
        app.buttons["Rating: highest first"].tap()
        XCTAssertEqual(sort.value as? String, "Rating: highest first")
        sort.tap()
        app.buttons["Date seen: newest first"].tap()
        XCTAssertEqual(entries.firstMatch.identifier, newest)
    }
}
