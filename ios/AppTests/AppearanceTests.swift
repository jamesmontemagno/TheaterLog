import Foundation
import SwiftUI
import Testing
import UIKit
@testable import TheaterLog

@Suite("Adaptive appearance") @MainActor
struct AppearanceTests {
    @Test func automaticPaletteFollowsTraitsWithoutSelectingRetro() {
        for style in [UIUserInterfaceStyle.light, .dark] {
            let traits = UITraitCollection(userInterfaceStyle: style)
            let expected: AppTheme = style == .dark ? .midnight : .light
            let automatic = UIColor(AppTheme.automatic.canvas).resolvedColor(with: traits)
            let explicit = UIColor(expected.canvas).resolvedColor(with: traits)
            #expect(automatic == explicit)
            #expect(AppTheme.automatic.radius(16) == expected.radius(16))
        }
        #expect(AppTheme.automatic.preferredColorScheme == nil)
    }

    @Test func adaptiveAccentIsReadableInBothAppearancesAndIncreasedContrast() {
        func luminance(_ color: UIColor, traits: UITraitCollection) -> Double {
            var red: CGFloat = 0, green: CGFloat = 0, blue: CGFloat = 0, alpha: CGFloat = 0
            color.resolvedColor(with: traits).getRed(&red, green: &green, blue: &blue, alpha: &alpha)
            func linear(_ value: CGFloat) -> Double {
                let value = Double(value)
                return value <= 0.04045 ? value / 12.92 : pow((value + 0.055) / 1.055, 2.4)
            }
            return 0.2126 * linear(red) + 0.7152 * linear(green) + 0.0722 * linear(blue)
        }
        for style in [UIUserInterfaceStyle.light, .dark] {
            for contrast in [UIAccessibilityContrast.normal, .high] {
                let traits = UITraitCollection(traitsFrom: [
                    UITraitCollection(userInterfaceStyle: style),
                    UITraitCollection(accessibilityContrast: contrast)
                ])
                let accent = luminance(UIColor(AppTheme.automatic.accent), traits: traits)
                let canvas = luminance(UIColor(AppTheme.automatic.canvas), traits: traits)
                #expect((max(accent, canvas) + 0.05) / (min(accent, canvas) + 0.05) >= 4.5)
            }
        }
    }
}
