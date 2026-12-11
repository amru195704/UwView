cask "uwview" do
  arch arm: "arm64", intel: "x64"

  version "2.0.3"
  sha256 arm:   "c0d70cabeaae3bfd7ace0636493cdb4ffa7e940bcb6bd01e24837869de32f161",
         intel: "cf8cf9484f94951dbe13f9264ba0b7a0d7a852183e2452f3cdddc85b55c7467a"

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
