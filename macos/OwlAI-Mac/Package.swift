// swift-tools-version: 5.9
import PackageDescription

let package = Package(
    name: "OwlAI",
    platforms: [
        .macOS(.v13)
    ],
    products: [
        .executable(name: "OwlAI", targets: ["OwlAI"])
    ],
    targets: [
        .executableTarget(
            name: "OwlAI",
            path: "Sources/OwlAI",
            linkerSettings: [
                .linkedFramework("AppKit"),
                .linkedFramework("SwiftUI"),
                .linkedFramework("ScreenCaptureKit"),
                .linkedFramework("AVFoundation"),
                .linkedFramework("CoreMedia"),
                .linkedFramework("Carbon")
            ]
        ),
        .testTarget(
            name: "OwlAITests",
            dependencies: ["OwlAI"],
            path: "Tests/OwlAITests"
        )
    ]
)

