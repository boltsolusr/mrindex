# File formats

All integers are little-endian. Up to version 1.5 the extensions were `.dcat` and `.dkey`; the contents are the same.

Since version 1.7 the program writes one disk per file. The format itself allows several; such files are split when opened.

## Catalog (.mrindex), version 1: not encrypted

`"DCAT"`, byte `1`, then a gzip stream with the catalog data (see `_write` in `linux/core.py`).

## Catalog (.mrindex), version 2: encrypted

| Offset | Size | Content |
|---|---|---|
| 0 | 5 | `"DCAT"`, byte `2` |
| 5 | 16 | key id, the same as in the key file |
| 21 | 16 | IV, random for every save |
| 37 | n | the same gzip stream, AES-256-CBC with PKCS#7 padding |
| 37+n | 32 | HMAC-SHA256 over everything before it |

`secret` is the 32 random bytes from the key file. AES key `= HMAC-SHA256(secret, "catalog-enc")`,
MAC key `= HMAC-SHA256(secret, "catalog-mac")`.

## Key file (.mrkey), 137 bytes

| Offset | Size | Content |
|---|---|---|
| 0 | 5 | `"DKEY"`, byte `1` |
| 5 | 16 | key id, random per key file |
| 21 | 4 | PBKDF2 iterations (600,000) |
| 25 | 16 | salt, random for every password change |
| 41 | 16 | IV |
| 57 | 48 | the 32-byte secret, AES-256-CBC with PKCS#7 padding |
| 105 | 32 | HMAC-SHA256 over everything before it |

`stretched = PBKDF2-HMAC-SHA256(password, salt, iterations, 32 bytes)`, with the password in Unicode NFC, UTF-8.
AES key `= HMAC-SHA256(stretched, "keyfile-enc")`, MAC key `= HMAC-SHA256(stretched, "keyfile-mac")`.

## What this does and does not protect

- MACs are verified before anything is decrypted.
- With only the catalog, guessing passwords is pointless: the secret is random and is not in that file.
  With the catalog *and* the key file, the password is the only protection left.
- Changing the password rewrites the key file only. An old copy of the key file keeps working with the old password.
- Still visible without the key: the file name, its size, when it changes, and the key id.
