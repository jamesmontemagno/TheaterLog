// swift-tools-version: 6.0
import PackageDescription

let package = Package(
    name: "TheaterLogCore",
    platforms: [.iOS("26.0"), .macOS(.v14)],
    products: [.library(name: "TheaterLogCore", targets: ["TheaterLogCore"])],
    targets: [
        .target(name: "TheaterLogCore"),
        .testTarget(name: "TheaterLogCoreTests", dependencies: ["TheaterLogCore"])
    ],
    swiftLanguageModes: [.v6]
)
