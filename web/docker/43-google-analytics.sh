#!/bin/sh
set -euf

NGINX_CONF="${1:-/etc/nginx/conf.d/default.conf}"
INDEX_HTML="${2:-/usr/share/nginx/html/index.html}"
GOOGLE_ANALYTICS_ID="${GOOGLE_ANALYTICS_ID:-}"
TAG_SOURCE="https://www.googletagmanager.com"
COLLECTION_SOURCES="$TAG_SOURCE https://*.google-analytics.com"
CONNECT_SOURCES="$COLLECTION_SOURCES https://*.google.com"

rewrite() {
    sed -e "$1" "$2" > "$2.ga"
    cat "$2.ga" > "$2"
    rm -f "$2.ga"
}

if [ -z "$GOOGLE_ANALYTICS_ID" ]; then
    rewrite "s| GOOGLE_ANALYTICS_SCRIPT_SRC_PLACEHOLDER||g; s| GOOGLE_ANALYTICS_IMG_SRC_PLACEHOLDER||g; s| GOOGLE_ANALYTICS_CONNECT_SRC_PLACEHOLDER||g" "$NGINX_CONF"
    exit 0
fi

if [ "$(printf '%s' "$GOOGLE_ANALYTICS_ID" | wc -l)" -ne 0 ] \
    || ! printf '%s' "$GOOGLE_ANALYTICS_ID" | grep -Eq '^G-[A-Z0-9]{4,20}$'; then
    echo "GOOGLE_ANALYTICS_ID is \"$GOOGLE_ANALYTICS_ID\", which is not a Google Analytics measurement ID. Copy it from the web data stream's details in Google Analytics, such as G-ABC123DEF4, or leave it unset. The web container did not start. Correct the setting and start it again." >&2
    exit 1
fi

rewrite "s| GOOGLE_ANALYTICS_SCRIPT_SRC_PLACEHOLDER| $TAG_SOURCE|g; s| GOOGLE_ANALYTICS_IMG_SRC_PLACEHOLDER| $COLLECTION_SOURCES|g; s| GOOGLE_ANALYTICS_CONNECT_SRC_PLACEHOLDER| $CONNECT_SOURCES|g" "$NGINX_CONF"
# A restart runs the script again on the page it already changed.
if ! grep -q 'name="google-analytics-id"' "$INDEX_HTML"; then
    rewrite "s|</head>|<meta name=\"google-analytics-id\" content=\"$GOOGLE_ANALYTICS_ID\"></head>|" "$INDEX_HTML"
fi
