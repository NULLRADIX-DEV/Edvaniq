"""Looks for secrets in container images: every layer, the configuration, and the strings inside binaries.

image_secrets.py <gitleaks> <gitleaks.toml> <docker-save.tar>...

Prints the rule and the place of a finding, never the value. Exit code 1 with a finding, 2 when it could not look.
"""
import gzip
import hashlib
import json
import os
import re
import subprocess
import sys
import tarfile
import tempfile

TEXT = re.compile(rb"[\x20-\x7e\t]{8,}")
WIDE = re.compile(rb"(?:[\x20-\x7e\t]\x00){8,}")
SETTING = re.compile(r'"([\w:.]*(?:secret|password|pwd|apikey|signingkey|privatekey|token|connectionstring))"\s*:\s*"(?!true"|false")[^"]', re.I)
VARIABLE = re.compile(r"^(\w*(?:secret|password|pwd|apikey|signingkey|privatekey|token)|connectionstrings_\w+)=.", re.I)

# Version numbers look like addresses, only our own files count here.
ADDRESS = "public-ipv4"
OWN = re.compile(r" (?:configuration|app/(?:.*/)?(?:Edvaniq\.(?!.*\.deps\.json)|appsettings)[^/]*|app/wwwroot/(?!_framework/).*)$")

# Published test keys that OpenSSL and GnuTLS ship for their self-tests.
KNOWN = re.compile(r" usr/(?:bin/openssl generic-api-key|lib/x86_64-linux-gnu/libgnutls\.so\.[\d.]+ private-key(?:-base64)?)$")


def readable(content):
    """A text as it is, of a binary its strings: .NET keeps the ones in the code as UTF-16."""
    if b"\0" not in content[:8192]:
        return content
    wide = (match.group().replace(b"\0", b"") for match in WIDE.finditer(content))
    return b"\n".join([*TEXT.findall(content), *wide])


def files(archive, layer):
    """Path and content of each file of a layer, also of one that a later layer deletes."""
    with tarfile.open(fileobj=archive.extractfile(layer), mode="r|*") as content:
        packed, plain = [], set()
        for entry in content:
            if not entry.isfile():
                continue
            data = content.extractfile(entry).read()
            plain.add(entry.name)
            if entry.name.endswith(".br"):
                packed.append(entry.name)
                continue
            yield entry.name, gzip.decompress(data) if data[:2] == b"\x1f\x8b" else data
        for name in packed:
            if name[:-3] not in plain:
                raise ValueError(f"{name} is packed and has no plain copy to look at")


def unpack(path, folder, places, seen):
    named = []

    def keep(place, content):
        text = readable(content)
        # the same library lies in many images, one look is enough
        content_hash = hashlib.sha256(text).digest()
        if text and content_hash not in seen:
            seen.add(content_hash)
            with open(os.path.join(folder, f"{len(places)}.txt"), "wb") as file:
                file.write(text)
            places.append(place)

    with tarfile.open(path) as archive:
        for image in json.load(archive.extractfile("manifest.json")):
            name = image["RepoTags"][0]
            raw = archive.extractfile(image["Config"]).read()
            config = json.loads(raw)
            keep(f"{name} configuration", json.dumps(config, indent=1).encode())
            named += [f"{name} sets {match.group(1)}" for line in config["config"].get("Env") or [] if (match := VARIABLE.match(line))]
            for layer, digest in zip(image["Layers"], config["rootfs"]["diff_ids"], strict=True):
                if digest in seen:
                    continue
                seen.add(digest)
                for file, content in files(archive, layer):
                    keep(f"{name} {file}", content)
                    if re.search(r"(^|/)appsettings[^/]*\.json$", file):
                        named += [f"{name} {file} sets {key}" for key in SETTING.findall(content.decode("utf-8-sig"))]
    return named


def scan(gitleaks, config, archives):
    with tempfile.TemporaryDirectory() as folder:
        texts, report = os.path.join(folder, "texts"), os.path.join(folder, "report.json")
        os.mkdir(texts)
        places, seen, found = [], set(), []
        for archive in archives:
            found += unpack(archive, texts, places, seen)
        subprocess.run([gitleaks, "dir", "--no-banner", "--redact", "--log-level", "error", "--exit-code", "0", "--config", config,
                        "--report-format", "json", "--report-path", report, texts], check=True)
        with open(report, encoding="utf8") as file:
            for finding in json.load(file):
                place = places[int(re.search(r"(\d+)\.txt$", finding["File"]).group(1))]
                rule = finding["RuleID"]
                if (rule != ADDRESS or OWN.search(place)) and not KNOWN.search(f"{place} {rule}"):
                    found.append(f"{place} matches {rule}")
        return sorted(set(found)), len(places)


def main(arguments):
    if len(arguments) < 3:
        print(__doc__)
        return 2
    found, count = scan(arguments[0], arguments[1], arguments[2:])
    for line in found:
        print(line)
    print(f"{len(found)} findings in {count} files and configurations")
    return 1 if found else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
