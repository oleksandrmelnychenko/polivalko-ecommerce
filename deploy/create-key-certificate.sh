#!/usr/bin/env sh
set -eu
umask 077

key_dir=${1:?Usage: create-key-certificate.sh /private/path/to/certificates [prefix]}
prefix=${2:-current}

case "$prefix" in
  '' | *[!A-Za-z0-9_-]*)
    echo 'Invalid certificate prefix. Use only ASCII letters, digits, underscores, or dashes.' >&2
    exit 2
    ;;
esac

if [ -L "$key_dir" ]; then
  echo 'Refusing to write into a symlinked certificate directory.' >&2
  exit 1
fi

mkdir -p -- "$key_dir"
chmod 750 -- "$key_dir"

key_file="${key_dir}/${prefix}.key"
crt_file="${key_dir}/${prefix}.crt"

if [ -e "$crt_file" ] || [ -L "$crt_file" ] || [ -e "$key_file" ] || [ -L "$key_file" ]; then
  echo 'Refusing to overwrite an existing certificate. Preserve it for decryption when rotating.' >&2
  exit 1
fi

cleanup() {
  rm -f -- "$key_file" "$crt_file"
}
trap cleanup INT TERM

if ! openssl req -x509 -newkey rsa:3072 -sha256 -nodes -days 3650 \
  -subj '/CN=PoliValko Data Protection/' \
  -addext 'basicConstraints=critical,CA:FALSE' \
  -addext 'keyUsage=critical,keyEncipherment,dataEncipherment' \
  -keyout "$key_file" -out "$crt_file"; then
  cleanup
  exit 1
fi

chmod 640 -- "$key_file" "$crt_file"
printf 'Certificate (%s) created in %s.\nGrant read-only group access to the container UID 1654 (e.g. chown root:1654 "%s" "%s" "%s" && chmod 750 "%s" && chmod 640 "%s" "%s"), and back it up separately from the database.\n' \
  "$prefix" "$key_dir" "$key_dir" "$key_file" "$crt_file" "$key_dir" "$key_file" "$crt_file"
