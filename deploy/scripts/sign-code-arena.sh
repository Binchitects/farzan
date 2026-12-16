#!/bin/sh
# SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
# Copyright (C) 2026 Binchitects
# Signs one Code Arena version this Arena holds (Admin -> Code Arena), with a code-signing certificate
# of the stack's own CA (certs/ca.key, which scripts/make-cert.sh made). From then on the app offers
# only signed builds, and Code Arena checks each update against that CA before it replaces itself.
#
#   sudo scripts/sign-code-arena.sh VERSION [--yes]   sign that version's builds (then publish it)
#   sudo scripts/sign-code-arena.sh --check           say whether the published version is signed (exit 1: not)
#
# What is signed is read from the release packages themselves, not from what the app says of them: each
# program is taken out of its package here and compared with the one the app would serve. Compare the
# package SHA-256s it prints with the release's SHA256SUMS before you answer yes.
#
# Writes signing/code-signing.key and .crt (made from the CA when missing, or within 30 days of their
# end; 3 years) and $DATA_DIR/code-arena-signature/, which the app reads and cannot write: VERSION/
# SHA256SUMS, SHA256SUMS.sig and code-signing.crt (the certificate, then the CA), and code-signing.crt,
# which turns signing on. A company's own code-signing certificate goes in signing/ as code-signing.crt
# and .key (RSA). The key stays on the host. Windows Authenticode signatures are not added.
set -eu
version="" yes=0 check=0
for a in "$@"; do
  case "$a" in
    --check) check=1 ;;
    --yes) yes=1 ;;
    -h|--help) sed -n '4,19p' "$0"; exit 0 ;;
    -*) echo "sign-code-arena: unknown option $a (--help)" >&2; exit 2 ;;
    *) version=$a ;;
  esac
done
cd "$(dirname "$0")/.."
die() { echo "sign-code-arena: $*" >&2; exit 1; }
command -v openssl >/dev/null || die "openssl is not installed"
command -v python3 >/dev/null || die "python3 is not installed"
data=$(sed -n 's/^DATA_DIR=//p' .env 2>/dev/null | tail -n 1 | tr -d '"'"'"' ')
[ -n "$data" ] || die "DATA_DIR is not set in .env"
held="$data/code-arena"
out="$data/code-arena-signature"
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT

if [ $check -eq 1 ]; then
  version=$(cat "$held/published" 2>/dev/null) || { echo "sign-code-arena: no version is published"; exit 0; }
  if [ -f "$out/$version/SHA256SUMS.sig" ] \
    && openssl x509 -in "$out/$version/code-signing.crt" -pubkey -noout > "$work/pub.pem" 2>/dev/null \
    && openssl dgst -sha256 -verify "$work/pub.pem" -signature "$out/$version/SHA256SUMS.sig" "$out/$version/SHA256SUMS" >/dev/null 2>&1; then
    echo "sign-code-arena: $version is signed by $(openssl x509 -in "$out/$version/code-signing.crt" -noout -subject | sed 's/^subject= *//')"
    exit 0
  fi
  echo "sign-code-arena: the published version, $version, is not signed (scripts/sign-code-arena.sh $version signs it)"
  exit 1
fi

[ -n "$version" ] || die "name the version to sign (--help)"
case "$version" in *[!0-9A-Za-z.-]*|.*) die "$version is not a version" ;; esac
[ -d "$held/$version" ] || die "there is no Code Arena $version in $held (Admin -> Code Arena adds it; run this as root if it cannot be read)"

# The list to sign, from each system's package: "SHA-256  SYSTEM/FILE". A served file that is not the package's stops it.
python3 -I - "$held/$version" > "$work/SHA256SUMS" <<'PY'
import hashlib, pathlib, sys, tarfile, zipfile

folder = pathlib.Path(sys.argv[1])
for system in sorted(p for p in folder.iterdir() if p.is_dir()):
    packages = [p for p in system.iterdir() if p.name.startswith("code-arena-") and (p.name.endswith(".tar.gz") or p.suffix == ".zip")]
    if len(packages) != 1:
        sys.exit(f"sign-code-arena: {system.name} does not hold one release package")
    package = packages[0]
    exe = ".exe" if system.name.startswith("win-") else ""
    inside = {}
    wanted = {"code-arena" + exe, "code-arena-ide" + exe}
    if package.suffix == ".zip":
        with zipfile.ZipFile(package) as z:
            for name in z.namelist():
                if name.count("/") <= 1 and name.rsplit("/", 1)[-1] in wanted:
                    inside[name.rsplit("/", 1)[-1]] = z.read(name)
    else:
        with tarfile.open(package) as t:
            for m in t.getmembers():
                if m.isfile() and m.name.count("/") <= 1 and m.name.rsplit("/", 1)[-1] in wanted:
                    inside[m.name.rsplit("/", 1)[-1]] = t.extractfile(m).read()
    served = {p.name: p for p in system.iterdir() if p.name in wanted}
    if "code-arena" + exe not in inside or set(served) != set(inside):
        sys.exit(f"sign-code-arena: {system.name}: the files the app serves are not the ones in {package.name}")
    for name, data in sorted(inside.items()):
        if served[name].read_bytes() != data:
            sys.exit(f"sign-code-arena: {system.name}/{name} is not the one in {package.name}: nothing is signed")
        print(f"{hashlib.sha256(data).hexdigest()}  {system.name}/{name}")
    digest = hashlib.sha256(package.read_bytes()).hexdigest()
    print(f"{digest}  {system.name}/{package.name}")
    print(f"  {digest}  {package.name}", file=sys.stderr)
PY
[ -s "$work/SHA256SUMS" ] || die "$version holds no builds"
echo "sign-code-arena: the packages of $version (their SHA-256 above): compare them with the release's SHA256SUMS" >&2
if [ $yes -eq 0 ]; then
  printf 'Sign Code Arena %s for every computer that updates from this Arena? [y/N] ' "$version"
  read -r answer || answer=""
  case "$answer" in y|Y|yes) ;; *) die "nothing signed" ;; esac
fi

mkdir -p signing
umask 077
# The certificate: the company's own when there; else one from this stack's CA, made again near its end.
if [ ! -f signing/code-signing.key ] || [ ! -f signing/code-signing.crt ] \
  || { [ -f certs/ca.key ] && ! openssl x509 -in signing/code-signing.crt -noout -checkend 2592000 >/dev/null 2>&1; }; then
  [ -f certs/ca.key ] && [ -f certs/ca.crt ] || die "no CA (certs/ca.key: scripts/make-cert.sh makes one) and no signing/code-signing.crt: nothing can sign"
  domain=$(sed -n 's/^DOMAIN=//p' .env | tail -n 1 | tr -d '"'"'"' ')
  cat > "$work/ext" <<EXT
basicConstraints=critical,CA:FALSE
keyUsage=critical,digitalSignature
extendedKeyUsage=codeSigning
EXT
  openssl req -new -nodes -newkey rsa:3072 -keyout "$work/code-signing.key" -out "$work/code-signing.csr" \
    -subj "/O=Farzan Arena/CN=Code Arena (${domain:-this stack})" 2>/dev/null
  openssl x509 -req -in "$work/code-signing.csr" -CA certs/ca.crt -CAkey certs/ca.key -CAcreateserial -CAserial "$work/ca.srl" \
    -out "$work/code-signing.crt" -days 1095 -sha256 -extfile "$work/ext" 2>/dev/null
  mv "$work/code-signing.key" signing/code-signing.key
  cat "$work/code-signing.crt" certs/ca.crt > signing/code-signing.crt
  echo "sign-code-arena: made signing/code-signing.crt from certs/ca.crt (3 years)"
fi
openssl dgst -sha256 -sign signing/code-signing.key -out "$work/SHA256SUMS.sig" "$work/SHA256SUMS" || die "signing failed (the key must be RSA)"

# The app (uid 1000) reads what is here, as root's files; the certificate at the top turns signing on.
mkdir -p "$out/$version"
chmod 755 "$out" "$out/$version"
install -m 644 "$work/SHA256SUMS" "$out/$version/SHA256SUMS"
install -m 644 "$work/SHA256SUMS.sig" "$out/$version/SHA256SUMS.sig"
install -m 644 signing/code-signing.crt "$out/$version/code-signing.crt"
install -m 644 signing/code-signing.crt "$out/code-signing.crt"
echo "sign-code-arena: signed $version with $(openssl x509 -in signing/code-signing.crt -noout -subject | sed 's/^subject= *//'): publish it in Admin -> Code Arena"
