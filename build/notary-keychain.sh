# notary-keychain.sh — 公証（notarytool）の資格情報を、ファイルのキーチェーン（AC_KEYCHAIN）から読む部品
# （2026-12-01 指示-20261201-17「画面のロック中でも公証できるようにする」。bash・zsh のどちらからも source する）
#
#   画面のロック中は、notarytool store-credentials を --keychain なしで登録したプロファイルが読めない
#   （「No Keychain password item found」）。ログインのキーチェーンのファイル（自動ロック無し）に登録した
#   プロファイルは、--keychain <ファイル> を付ければロック中でも読める。署名（codesign）はもともとロック中も通る。
#
#   使い方:
#     . <この部品>
#     notary_setup "<プロファイル名>" [local.env …] || exit 1   # ビルドを始める前に 1 回（読めなければ止める）
#     notary submit "<zip・dmg>" --wait                          # xcrun notarytool <…> --keychain-profile … [--keychain …]
#
#   AC_KEYCHAIN（例 $HOME/Library/Keychains/login.keychain-db）:
#     - 環境変数か、notary_setup に渡した local.env の AC_KEYCHAIN= の行から読む。どちらにも無ければ今までどおり（--keychain を付けない）。
#     - 設定があっても、そのファイルにプロファイルが無ければ（オーナーの登録の前など）今までの保管場所に戻る。
#   NOTARY_SKIP_CHECK=1 で、ビルドの前の確かめ（notarytool history）を省ける（ネットワークの無い所での空の実行など）。
#
#   ロック中でも読めるようにする登録（オーナー・1 回だけ。2026-12-01 に API キーで済み）:
#     xcrun notarytool store-credentials uwviewpro-notary --keychain ~/Library/Keychains/login.keychain-db \
#       --key ~/.appstoreconnect/private_keys/AuthKey_<キー ID>.p8 --key-id <キー ID> --issuer <Issuer ID>

notary_setup() {
    NOTARY_PROFILE_ACTIVE="$1"; shift
    NOTARY_KC_FILE=""
    if [ -z "${AC_KEYCHAIN:-}" ]; then
        for _env in "$@"; do
            [ -f "$_env" ] || continue
            _kc=$(sed -n 's/^AC_KEYCHAIN=//p' "$_env" | tail -1 | sed -e 's/^"//' -e 's/"$//' -e "s#^\\\$HOME#$HOME#" -e "s#^~#$HOME#")
            if [ -n "$_kc" ]; then AC_KEYCHAIN="$_kc"; break; fi
        done
    fi
    if [ -n "${AC_KEYCHAIN:-}" ]; then
        if [ -n "${NOTARY_SKIP_CHECK:-}" ] || xcrun notarytool history --keychain-profile "$NOTARY_PROFILE_ACTIVE" --keychain "$AC_KEYCHAIN" >/dev/null 2>&1; then
            NOTARY_KC_FILE="$AC_KEYCHAIN"
            echo "  公証の資格情報: $NOTARY_PROFILE_ACTIVE（$AC_KEYCHAIN。画面のロック中も読める）"
            return 0
        fi
        echo "  （$AC_KEYCHAIN に公証のプロファイル $NOTARY_PROFILE_ACTIVE が無いか読めないので、今までの保管場所から読みます）" >&2
    fi
    if [ -n "${NOTARY_SKIP_CHECK:-}" ] || xcrun notarytool history --keychain-profile "$NOTARY_PROFILE_ACTIVE" >/dev/null 2>&1; then
        echo "  公証の資格情報: $NOTARY_PROFILE_ACTIVE（今までの保管場所。画面のロック中は読めない）"
        return 0
    fi
    echo "✗ 公証の資格情報が読めません（プロファイル $NOTARY_PROFILE_ACTIVE）。ビルドを始める前に止めます。" >&2
    echo "  画面のロック中なら、ログインのキーチェーンへの登録をオーナーに頼む:" >&2
    echo "    xcrun notarytool store-credentials $NOTARY_PROFILE_ACTIVE --keychain ~/Library/Keychains/login.keychain-db （API キーで）" >&2
    echo "  登録してあれば AC_KEYCHAIN=\$HOME/Library/Keychains/login.keychain-db を local.env か環境変数に。" >&2
    return 1
}

# xcrun notarytool <サブコマンド> <引数…> に、プロファイルと（あれば）--keychain を付けて呼ぶ
notary() {
    if [ -n "${NOTARY_KC_FILE:-}" ]; then
        xcrun notarytool "$@" --keychain-profile "$NOTARY_PROFILE_ACTIVE" --keychain "$NOTARY_KC_FILE"
    else
        xcrun notarytool "$@" --keychain-profile "$NOTARY_PROFILE_ACTIVE"
    fi
}

# エラーの案内に出す「log の取り方」
notary_log_hint() {
    if [ -n "${NOTARY_KC_FILE:-}" ]; then echo "xcrun notarytool log <id> --keychain-profile $NOTARY_PROFILE_ACTIVE --keychain $NOTARY_KC_FILE"
    else echo "xcrun notarytool log <id> --keychain-profile $NOTARY_PROFILE_ACTIVE"; fi
}
