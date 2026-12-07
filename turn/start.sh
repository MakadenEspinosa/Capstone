#!/bin/sh
set -eu

for ip in "${TURN_PUBLIC_IP:-}" "${TURN_PRIVATE_IP:-}"; do
    case "$ip" in
        ''|*[!0-9.]*) echo "TURN addresses must be IPv4 addresses." >&2; exit 1 ;;
    esac
    if ! printf '%s\n' "$ip" | awk -F. 'NF != 4 { exit 1 } { for (i = 1; i <= 4; i++) if ($i !~ /^[0-9]+$/ || $i > 255) exit 1 }'; then
        echo "TURN addresses must be IPv4 addresses." >&2
        exit 1
    fi
done

secret=$(cat /run/secrets/turn_auth_secret)
case "$secret" in
    *[!0-9a-f]*|'') echo "TURN secret must contain 64 lowercase hexadecimal characters." >&2; exit 1 ;;
esac
if [ "${#secret}" -ne 64 ]; then
    echo "TURN secret must contain 64 lowercase hexadecimal characters." >&2
    exit 1
fi

umask 077
cat /etc/coturn/turnserver-base.conf > /tmp/turnserver.conf
printf 'listening-ip=%s\nrelay-ip=%s\nexternal-ip=%s/%s\nstatic-auth-secret=%s\n' \
    "$TURN_PRIVATE_IP" "$TURN_PRIVATE_IP" "$TURN_PUBLIC_IP" "$TURN_PRIVATE_IP" "$secret" >> /tmp/turnserver.conf
unset secret
exec turnserver -c /tmp/turnserver.conf
