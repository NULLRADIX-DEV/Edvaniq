"""Proves that the secret scan sees what it should: made-up secrets go in, each one has to come out.

check_secret_scan.py <gitleaks> <gitleaks.toml>
"""
import base64
import os
import secrets
import subprocess
import sys
import tempfile


def key(*kind):
    made = subprocess.run(["openssl", "genpkey", *kind], capture_output=True, check=True).stdout
    return made.decode(), base64.b64encode(
        subprocess.run(["openssl", "pkcs8", "-topk8", "-nocrypt", "-outform", "DER"], input=made, capture_output=True, check=True).stdout).decode()


def texts():
    word = secrets.token_hex(24)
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
    }, {
        "a placeholder": "Server=db;User ID=planning;Password={password};Database=planningdb",
        "a placeholder in an address": "mysql://planning:{password}@db:3306/planningdb",
        "an address without a password": "https://edvaniq.example.org:8080/planning",
    }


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
    for problem in problems:
        print(problem)
    print(f"{len(problems)} problems with the secret scan")
    return 1 if problems else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
