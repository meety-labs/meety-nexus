#!/usr/bin/env bash
# Compares everything inside the container image with public lists of known security holes. Prints those
# that a newer version already closes, and fails if one of them is high or critical. Changes nothing.
# Run by hand: before a release on the image of the release candidate, and when a notice about the base image
# appears. No pipeline calls it.
#
# The scanner gets the image as a file. It must not get the socket of Docker, which would let it control
# the whole computer, and its image is named by its digest, so that nobody can exchange it.
#
# Usage: ci/scan-image.sh IMAGE    for example russlank/meety-nexus:0.4.8. Needs Docker and the internet.
set -euo pipefail

scanner="anchore/grype:v0.122.1@sha256:661583704a253c0448ed63998b5ea2cd9d5a76ee71eedc4aed439b8ce3e93a1c"
image="${1:?Usage: ci/scan-image.sh IMAGE}"

work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
docker image inspect "$image" >/dev/null 2>&1 || docker pull -q "$image" >/dev/null
docker save "$image" -o "$work/image.tar"
chmod 644 "$work/image.tar" # The scanner is not root in its container. The image holds no secrets.
docker run --rm --cap-drop ALL --security-opt no-new-privileges -e GRYPE_CHECK_FOR_APP_UPDATE=false \
  -v "$work/image.tar:/image.tar:ro" "$scanner" docker-archive:/image.tar --only-fixed --fail-on high
