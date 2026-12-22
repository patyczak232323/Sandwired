#!/usr/bin/env bash
# Builds one platform inside a unityci/editor container; called by .gitea/workflows/unity-build.yml.
#   build.sh <Unity build target> <output file or folder, inside the build folder>
# Needs UNITY_LICENSE, UNITY_EMAIL and UNITY_PASSWORD in the environment.
set -euo pipefail

target="$1"
source="$PWD"
here="$source/Tools/GiteaRunner/unity"
project="${UNITY_PROJECT:-/project}"
secrets="$(mktemp -d /dev/shm/unity.XXXXXX)"

if [ -n "${ANDROID_KEYSTORE_BASE64:-}" ]; then
	printf '%s' "$ANDROID_KEYSTORE_BASE64" | base64 -d >"$secrets/sandwired.keystore"
	export ANDROID_KEYSTORE_FILE="$secrets/sandwired.keystore"
	ANDROID_VERSION_CODE="$(git rev-list --count HEAD)" # grows with every commit, so Android accepts the newer APK
	export ANDROID_VERSION_CODE
fi
unset ANDROID_KEYSTORE_BASE64

cleanup() {
	if [ -f "$secrets/activated" ]; then
		echo "Returning the Unity licence"
		unity -quit -returnlicense -username "@secret-file:$secrets/email" -password "@secret-file:$secrets/password" >/dev/null || true
	fi
	rm -rf "$secrets"
}
trap cleanup EXIT

# Runs the editor with the @secret-file arguments filled in (see secret-args.c).
unity() {
	xvfb-run -a env LD_PRELOAD="$secrets/secret-args.so" "$UNITY_PATH/Editor/Unity" -batchmode -nographics -logFile /dev/stdout "$@"
}

version="$(sed -n 's/^m_EditorVersion: //p' ProjectSettings/ProjectVersion.txt)"
if [ "$version" != "$(cat "$UNITY_PATH/version")" ]; then
	echo "::error::The project needs Unity $version. Change the image in .gitea/workflows/unity-build.yml."
	exit 1
fi

gcc -shared -fPIC -O1 -o "$secrets/secret-args.so" "$here/secret-args.c" -ldl

# A Personal licence is activated with its serial and the account. The licence file carries the
# serial in DeveloperData (base64, after 4 bytes).
umask 077
printf '%s' "$UNITY_EMAIL" >"$secrets/email"
printf '%s' "$UNITY_PASSWORD" >"$secrets/password"
printf '%s' "$UNITY_LICENSE" | python3 -c '
import base64, re, sys
m = re.search(r"<DeveloperData Value=\"([^\"]+)\"", sys.stdin.read())
if not m: sys.exit("::error::No serial in UNITY_LICENSE")
sys.stdout.write(base64.b64decode(m.group(1))[4:].decode())' >"$secrets/serial"
echo "::add-mask::$(cat "$secrets/serial")"
unset UNITY_LICENSE UNITY_EMAIL UNITY_PASSWORD
umask 022

for try in 1 2 3; do
	if unity -quit -serial "@secret-file:$secrets/serial" -username "@secret-file:$secrets/email" -password "@secret-file:$secrets/password" |
		{ grep -iE 'licens|activat|error' || true; }; then
		touch "$secrets/activated"
		break
	fi
	[ "$try" -lt 3 ] || { echo "::error::Unity was not activated. Check UNITY_EMAIL and UNITY_PASSWORD in the repository secrets."; exit 1; }
	sleep $((15 * try))
done

# The project lives in a volume kept between builds, so Unity's Library stays and only changed
# files are imported again. Everything else is brought to exactly this commit.
mkdir -p "$project"
git config --global --add safe.directory '*'
[ -d "$project/.git" ] || git init -q "$project"
git -C "$project" fetch -q --depth=1 "file://$source" HEAD
git -C "$project" checkout -q -f --detach FETCH_HEAD
git -C "$project" clean -q -ffdx -e /Library
cp "$here/GiteaBuild.cs" "$project/Assets/Editor/"

rm -rf "$source/build"
export BUILD_OUTPUT="$source/build/$2"
unity -projectPath "$project" -buildTarget "$target" -executeMethod GiteaBuild.Build

# IL2CPP leaves its debug files next to the player; they are not part of the game.
rm -rf "$source"/build/*/*_BackUpThisFolder_ButDontShipItWithYourGame "$source"/build/*_BackUpThisFolder_ButDontShipItWithYourGame
ls -la "$source/build"
