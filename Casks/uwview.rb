cask "uwview" do
  arch arm: "arm64", intel: "x64"

  version "2.0.4"
  sha256 arm:   "b3651168ab4a653bf41b6ed7b5f46169e0d46d0d30c93ace709585de3e7cffa8",
         intel: "243fb8048dc31feac58b43f518031e46ca2ca8360c2eb3493bf1eb8e03792f18"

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
