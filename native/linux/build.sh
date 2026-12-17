#!/bin/sh
# Builds the Wayland capture helper. Needs libpipewire-0.3-dev and libglib2.0-dev; at run time it uses
# the copies that every PipeWire desktop already has.
set -eu
cd "$(dirname "$0")"
out="${1:-showflow-capture}"
${CC:-cc} -O2 -Wall -Wextra -Wno-missing-field-initializers -o "$out" showflow-capture.c \
  $(pkg-config --cflags --libs libpipewire-0.3 gio-unix-2.0) -lpthread
