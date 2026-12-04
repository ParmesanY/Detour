#!/bin/bash
set -o errexit
set -o pipefail
set -o nounset

__dir="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
if [[ ! -d "${NDK_HOME:-}" ]]; then
  echo "Android NDK: NDK_HOME not found. Please set env \$NDK_HOME"
  exit 1
fi

if [[ ! -f "$__dir/byedpi/main.c" ]]; then
  echo "ByeDPI sources not found in $__dir/byedpi (initialize submodule first)"
  exit 1
fi

TMPDIR=$(mktemp -d)
clear_tmp () {
  rm -rf "$TMPDIR"
}
trap 'echo -e "Aborted, error $? in command: $BASH_COMMAND"; trap ERR; clear_tmp; exit 1' ERR INT

ABIS="armeabi-v7a arm64-v8a x86 x86_64"

mkdir -p "$TMPDIR/jni"
pushd "$TMPDIR" >/dev/null
ln -s "$__dir/byedpi" jni/byedpi

cat > jni/Android.mk <<'BYEDPIMK'
LOCAL_PATH := $(call my-dir)/byedpi

include $(CLEAR_VARS)
LOCAL_MODULE    := ciadpi
LOCAL_SRC_FILES := \
	packets.c \
	main.c \
	conev.c \
	proxy.c \
	desync.c \
	mpool.c \
	extend.c
LOCAL_C_INCLUDES := $(LOCAL_PATH)
LOCAL_CFLAGS += -D_DEFAULT_SOURCE -std=c99 -O2 -Wall -Wno-unused -Wextra -Wno-unused-parameter -fPIE
LOCAL_LDFLAGS += -pie -Wl,--build-id=none -Wl,--hash-style=gnu -Wl,-z,max-page-size=16384 -Wl,-z,common-page-size=16384
include $(BUILD_EXECUTABLE)
BYEDPIMK

"$NDK_HOME/ndk-build" \
    NDK_PROJECT_PATH=. \
    APP_BUILD_SCRIPT=jni/Android.mk \
    "APP_ABI=$ABIS" \
    APP_PLATFORM=android-24 \
    NDK_LIBS_OUT="$TMPDIR/libs" \
    NDK_OUT="$TMPDIR/obj"

# Stage as libciadpi.so so Android extracts it into nativeLibraryDir with exec permissions.
mkdir -p "$__dir/libs-byedpi"
for abi in $ABIS; do
  mkdir -p "$__dir/libs-byedpi/$abi"
  cp "$TMPDIR/libs/$abi/ciadpi" "$__dir/libs-byedpi/$abi/libciadpi.so"
  chmod 755 "$__dir/libs-byedpi/$abi/libciadpi.so"
done

popd >/dev/null
clear_tmp
ls -la "$__dir/libs-byedpi"/*/*