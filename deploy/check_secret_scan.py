"""Proves that the secret scan sees what it should: made-up secrets go in, each one has to come out.

check_secret_scan.py <gitleaks> <gitleaks.toml>
"""
import base64
import io
import json
import os
import secrets
import subprocess
import sys
import tarfile
import tempfile

import image_secrets


def key(*kind):
    made = subprocess.run(["openssl", "genpkey", *kind], capture_output=True, check=True).stdout
    return made.decode(), base64.b64encode(
        subprocess.run(["openssl", "pkcs8", "-topk8", "-nocrypt", "-outform", "DER"], input=made, capture_output=True, check=True).stdout).decode()


def texts():
    word = secrets.token_hex(24)
    # too little entropy for the default rules, always with digits since plain letters are allowed
    weak = f"{secrets.token_hex(2)}{secrets.randbelow(100):02}" * 8
    pem, curve = key("-algorithm", "EC", "-pkeyopt", "ec_paramgen_curve:P-256")
    _, rsa = key("-algorithm", "RSA", "-pkeyopt", "rsa_keygen_bits:2048")
    return {
        "a key as PEM": pem,
        "an EC key as bare base64": curve,
        "an RSA key as bare base64": rsa,
        "a connection string": f"Server=db;Port=3306;User ID=planning;Password={word};Database=planningdb",
        "a connection string in JSON": '{ "planningdb": "Server=db;Uid=planning;Pwd=%s;" }' % word,
        "a connection string with a weak password": "Server=db;User=planning;Password=" + "-".join(["Sommer", "Regen", "2026"]),
        "a password in an address": f"mysql://planning:{word}@db:3306/planningdb",
        "a client secret": f"BackendToken__ClientSecret={word}",
        "a client secret with little entropy": f"BackendToken__ClientSecret={weak}",
        "a client secret in JSON": '{ "ClientSecret": "%s" }' % weak,
        "the secret of a client": f"Tokens__Clients__web__Secret={weak}",
        "the secret of a client in code": f'["Tokens:Clients:web:Secret"] = "{weak}"',
        "a public address": ".".join(["11", "1", "0", "7"]),
    }, {
        "a placeholder": "Server=db;User ID=planning;Password={password};Database=planningdb",
        "a placeholder in an address": "mysql://planning:{password}@db:3306/planningdb",
        "a placeholder for a client secret": "Tokens__Clients__web__Secret=<the same value as in InternalToken__ClientSecret>",
        "a client secret from a command": "BackendToken__ClientSecret=$(openssl rand -hex 32)",
        "a client secret from a variable": "ClientSecret = TheSecretOfAnotherInternalClientOfIdentity",
        "a client secret for tests": "ClientSecret = \"only-for-tests-and-made-of-plain-words\"",
        "an address without a password": "https://edvaniq.example.org:8080/planning",
        "a version in generated code": '[GeneratedCode("Microsoft.Gen.Logging", "11.1.0.0")]',
    }


def layer(files):
    packed = io.BytesIO()
    with tarfile.open(fileobj=packed, mode="w") as tar:
        for name, content in files.items():
            entry = tarfile.TarInfo(name)
            entry.size = len(content)
            tar.addfile(entry, io.BytesIO(content))
    return packed.getvalue()


def image(path):
    """An archive like docker save writes it, with a secret at every place that could hide one."""
    word = secrets.token_hex(24)
    connection = f"Server=db;User ID=x;Password={word};"
    layers = [
        layer({"app/left.txt": connection.encode()}),
        layer({"app/.wh.left.txt": b"", "app/Edvaniq.Sample.dll": b"MZ\0\0" + connection.replace("ID=x", "ID=y").encode("utf-16-le") + b"\0\0",
               "app/appsettings.json": json.dumps({"Mail": {"Password": "short"}, "Route": {"BackendToken": "true"}}).encode()}),
    ]
    config = {"config": {"Env": ["PATH=/usr/bin", "MAIL_PASSWORD=short"]}, "history": [{"created_by": f"RUN x '{connection}'"}],
              "rootfs": {"diff_ids": ["one", "two"]}}
    content = {"config.json": json.dumps(config).encode(), "0.tar": layers[0], "1.tar": layers[1],
               "manifest.json": json.dumps([{"Config": "config.json", "RepoTags": ["sample"], "Layers": ["0.tar", "1.tar"]}]).encode()}
    with open(path, "wb") as file:
        file.write(layer(content))
    return [
        "sample app/Edvaniq.Sample.dll matches connection-string-password",
        "sample app/appsettings.json sets Password",
        "sample app/left.txt matches connection-string-password",
        "sample configuration matches connection-string-password",
        "sample sets MAIL_PASSWORD",
    ]


def main(arguments):
    if len(arguments) != 2:
        print(__doc__)
        return 2
    gitleaks, config = arguments
    problems = []
    with tempfile.TemporaryDirectory() as folder:
        path = os.path.join(folder, "sample.txt")
        for expected, samples in zip((1, 0), texts(), strict=True):
            for name, text in samples.items():
                with open(path, "w", encoding="utf8") as file:
                    file.write(text + "\n")
                code = subprocess.run([gitleaks, "dir", "--no-banner", "--redact", "--config", config, path], capture_output=True, check=False).returncode
                if code != expected:
                    problems.append(f"{name} is {'missed' if expected else 'reported'}")
        archive = os.path.join(folder, "image.tar")
        expected = image(archive)
        found, _ = image_secrets.scan(gitleaks, config, [archive])
        problems += [f"image: {line} is missed" for line in expected if line not in found]
        problems += [f"image: {line} is wrong" for line in found if line not in expected]
    for problem in problems:
        print(problem)
    print(f"{len(problems)} problems with the secret scan")
    return 1 if problems else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
