cask "uwview" do
  arch arm: "arm64", intel: "x64"

  version "3.1.0"
  sha256 arm:   "a9fc025e1124149bc5f65c4a7c78a07f6e2051319e108ddbd62c3b420f2aac3c",
         intel: "1225675b5a9ef30c2fae8acd2350a0c054a93ca54ce0111e2976d7f1bf867c93"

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
