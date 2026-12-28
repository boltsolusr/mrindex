#!/bin/sh
# Bouwt mrindex_<versie>_all.deb. Nodig: dpkg-deb (standaard op Debian/Ubuntu).
set -eu
cd "$(dirname "$0")"
VERSION=$(sed -n 's/^VERSION = "\(.*\)"/\1/p' ui.py)
ID=io.github.boltsolusr.MrIndex
D=$(mktemp -d); trap 'rm -rf "$D"' EXIT
chmod 755 "$D"
install -Dm755 mrindex "$D/usr/bin/mrindex"
install -Dm644 -t "$D/usr/share/mrindex" core.py ui.py lang.py ../shared/strings.tsv ../shared/splash.jpg
install -Dm755 -t "$D/usr/share/mrindex" mrindex-helper
install -Dm644 -t "$D/usr/share/polkit-1/actions" data/$ID.policy
install -Dm644 -t "$D/usr/share/applications" data/$ID.desktop
install -Dm644 -t "$D/usr/share/icons/hicolor/scalable/apps" data/$ID.svg
install -Dm644 -t "$D/usr/share/mime/packages" data/mrindex.xml
install -Dm644 ../LICENSE "$D/usr/share/doc/mrindex/copyright"
mkdir -p "$D/DEBIAN"
cat > "$D/DEBIAN/control" <<CTL
Package: mrindex
Version: $VERSION
Section: utils
Priority: optional
Architecture: all
Depends: python3 (>= 3.10), python3-gi, gir1.2-gtk-4.0 (>= 4.6), python3-cryptography, pkexec | policykit-1
Recommends: 7zip | p7zip-full
Suggests: 7zip-rar | p7zip-rar
Conflicts: schijfkast
Replaces: schijfkast
Installed-Size: $(du -sk "$D/usr" | cut -f1)
Maintainer: boltsolusr <boltsolusr@users.noreply.github.com>
Homepage: https://github.com/boltsolusr/mrindex
Description: searchable offline catalog of disks and USB drives
 Indexes the contents of USB drives, hard disks, CDs and folders into one
 small catalog file per disk, so you can find a file while the disk is in a drawer.
 Catalog files are interchangeable with the Windows version.
CTL
# Een Python-programma laat anders .pyc-bestanden achter bij het verwijderen.
cat > "$D/DEBIAN/postinst" <<'PI'
#!/bin/sh
set -e
if [ "$1" = configure ] && command -v py3compile >/dev/null; then py3compile -p mrindex /usr/share/mrindex; fi
PI
cat > "$D/DEBIAN/prerm" <<'PR'
#!/bin/sh
set -e
rm -rf /usr/share/mrindex/__pycache__
PR
chmod 755 "$D/DEBIAN/postinst" "$D/DEBIAN/prerm"
mkdir -p ../dist
dpkg-deb --root-owner-group -Zxz --build "$D" "../dist/mrindex_${VERSION}_all.deb"
