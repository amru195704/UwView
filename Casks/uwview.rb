cask "uwview" do
  arch arm: "arm64", intel: "x64"

  version "2.0.1"
  sha256 arm:   "f6af775d4077c674ae93c40c6c038a195a7711bd79fe249599a87ed0ffd417be",
         intel: "135dacc6a4f7b2ff667e0d80d1be92dfe9e60d5223768021746f66d43ef20b72"

  url "https://github.com/amru195704/UwView/releases/download/v#{version}/UwView-#{version}-mac-#{arch}.dmg"
  name "UwView"
  desc "Open and search huge text/log files, with the uvf command"
  homepage "https://github.com/amru195704/UwView"

  livecheck do
    url :url
    strategy :github_latest
  end

  app "UwView.app"
  binary "#{appdir}/UwView.app/Contents/MacOS/uvf"
end
