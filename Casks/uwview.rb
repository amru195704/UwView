cask "uwview" do
  arch arm: "arm64", intel: "x64"

  version "2.0.5"
  sha256 arm:   "5d620561661dedc57c236b0438797d34a02b3b39a2d0091a19602176c87c42c9",
         intel: "a68a45dac685c4df965320d72016bf2aeab652b2a32d4ccebf0343d28cef9393"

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
