cask "uwview" do
  arch arm: "arm64", intel: "x64"

  version "2.0.2"
  sha256 arm:   "7a38b449f10ab652d552e49019caa3461a1b14a72e2895df850c3978ed5c4b79",
         intel: "3fe0df7452bc5d0f6ebfa26a3a2a6ada8b2abad932cbed7961b1208fad86bb05"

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
