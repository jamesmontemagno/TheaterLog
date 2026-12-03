import SwiftUI
import Testing
import UIKit
@testable import TheaterLog

@Suite("Tab bar contrast") @MainActor
struct AppearanceTests {
    @Test func iconsAndLabelsRemainLegibleInEveryThemeAndLayout() throws {
        for theme in AppTheme.allCases {
            let appearance = theme.tabBarAppearance
            let background = try #require(appearance.backgroundColor)
            for style in [UIUserInterfaceStyle.light, .dark] {
                let traits = UITraitCollection(userInterfaceStyle: style)
                for layout in [appearance.stackedLayoutAppearance, appearance.inlineLayoutAppearance,
                               appearance.compactInlineLayoutAppearance] {
                    for state in [layout.normal, layout.selected] {
                        let icon = try #require(state.iconColor)
                        let title = try #require(state.titleTextAttributes[.foregroundColor] as? UIColor)
                        for color in [icon, title] {
                            let foregroundLuminance = try luminance(color, traits: traits)
                            let backgroundLuminance = try luminance(background, traits: traits)
                            let contrast = (max(foregroundLuminance, backgroundLuminance) + 0.05) /
                                (min(foregroundLuminance, backgroundLuminance) + 0.05)
                            #expect(contrast >= 4.5, "Insufficient tab contrast for \(theme.rawValue)")
                        }
                    }
                }
            }
        }
    }

    private func luminance(_ color: UIColor, traits: UITraitCollection) throws -> Double {
        var red: CGFloat = 0, green: CGFloat = 0, blue: CGFloat = 0, alpha: CGFloat = 0
        try #require(color.resolvedColor(with: traits).getRed(&red, green: &green, blue: &blue, alpha: &alpha))
        #expect(alpha == 1)
        func linear(_ component: CGFloat) -> Double {
            let value = Double(component)
            return value <= 0.04045 ? value / 12.92 : pow((value + 0.055) / 1.055, 2.4)
        }
        return 0.2126 * linear(red) + 0.7152 * linear(green) + 0.0722 * linear(blue)
    }
}
