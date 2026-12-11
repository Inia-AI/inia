#!/bin/sh
# Makes the stack's secrets on its first start and keeps them in the secrets volume for every later
# start. Postgres takes its password only when it creates its data directory, so a new password
# would lock the platform out of the data it already has. Prints no secret.
set -eu

ROOT=/run/inia
DATABASE=inia

mkdir -p "$ROOT/postgres" "$ROOT/platform" "$ROOT/runtime" "$ROOT/aws" "$ROOT/model-credentials"

keep() {
    if [ ! -s "$1" ]; then
        head -c 48 /dev/urandom | base64 | tr -d '\n/+=' > "$1.new"
        mv "$1.new" "$1"
        echo "Made $(basename "$(dirname "$1")")/$(basename "$1")"
    fi
}

keep "$ROOT/postgres/password"
keep "$ROOT/platform/Jwt__SecretKey"
keep "$ROOT/platform/OpenIddict__ClientSecret"
keep "$ROOT/runtime/AUTH_TOKEN"
keep "$ROOT/platform/PlatformSettings__AgentRuntime__McpTokenSigningKey"

cp "$ROOT/runtime/AUTH_TOKEN" "$ROOT/platform/PlatformSettings__AgentRuntime__AuthToken"
for context in CoreDbConnection UserDataDbConnection; do
    printf 'Host=postgres;Port=5432;Database=%s;Username=%s;Password=%s' \
        "$DATABASE" "$DATABASE" "$(cat "$ROOT/postgres/password")" > "$ROOT/platform/ConnectionStrings__$context"
done

# Compose cannot hand a file to the runtime, whose file system is read-only, so the runtime reads
# this copy of the key. Every start refreshes it.
cp /run/configs/anthropic_api_key "$ROOT/runtime/ANTHROPIC_API_KEY"

# A stack that calls Bedrock gets its AWS credentials twice: as a shared credentials file for the
# platform, and in credential_process form for the runtime's runs. Every start writes them again,
# so new temporary credentials take effect, and a stack back on the Anthropic API keeps none.
rm -f "$ROOT/aws/credentials" "$ROOT/model-credentials/credentials.json"
if [ -f /run/configs/aws_access_key_id ]; then
    key_id=$(tr -d '\n' < /run/configs/aws_access_key_id)
    secret_key=$(tr -d '\n' < /run/configs/aws_secret_access_key)
    session_token=$(tr -d '\n' < /run/configs/aws_session_token)
    token_line=""
    token_field=""
    if [ -n "$session_token" ]; then
        token_line="aws_session_token = $session_token"
        token_field=",\"SessionToken\":\"$session_token\""
    fi
    printf '[default]\naws_access_key_id = %s\naws_secret_access_key = %s\n%s\n' \
        "$key_id" "$secret_key" "$token_line" > "$ROOT/aws/credentials"
    printf '{"Version":1,"AccessKeyId":"%s","SecretAccessKey":"%s"%s}\n' \
        "$key_id" "$secret_key" "$token_field" > "$ROOT/model-credentials/credentials.json"
    chmod 0400 "$ROOT/aws/credentials"
    # Every run of the runtime reads it under its own uid, and the sandbox denies its folder.
    chmod 0444 "$ROOT/model-credentials/credentials.json"
fi

# The runtime reads its files as uid 1000; every other service reads as root.
chmod 0400 "$ROOT"/postgres/* "$ROOT"/platform/* "$ROOT"/runtime/*
chown 1000:1000 "$ROOT"/runtime/*
