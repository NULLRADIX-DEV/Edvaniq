"""Starts every process of compose.yml with made-up secrets and nothing it could reach, then looks for them.

canary.py <docker compose config as json, each env file resolved to ENV_FILE_...=its name>

Fails if a secret shows up in a log or an answer. Prints the name of the setting, never its value.
"""
import http.client
import json
import os
import re
import secrets
import subprocess
import sys
import tempfile
import time

OWN = re.compile(r"/nullradix-dev/edvaniq/")
NOWHERE = "127.0.0.1"
DEADLINE = 90


def docker(*arguments, check=True):
    done = subprocess.run(["docker", *arguments], capture_output=True, text=True, encoding="utf8", errors="replace", check=False)
    if check and done.returncode:
        raise RuntimeError(f"docker {arguments[0]} failed: {done.stderr.strip()}")
    return done


def signing_key():
    made = subprocess.run(["openssl", "genpkey", "-algorithm", "EC", "-pkeyopt", "ec_paramgen_curve:P-256"], capture_output=True, check=True)
    packed = subprocess.run(["openssl", "pkcs8", "-topk8", "-nocrypt"], input=made.stdout, capture_output=True, check=True)
    return "".join(line for line in packed.stdout.decode().splitlines() if not line.startswith("-----"))


def settings_of(file, broken):
    """What an env file of the server holds: settings, and which part of each one is the secret."""
    word = secrets.token_hex(24)
    if file == "app.env":
        return {}, {}
    if file == "identity-tokens.env":
        found = {"Tokens__SigningKey": signing_key(), "Tokens__PreviousSigningKey": signing_key(),
                 "Tokens__Clients__web__Secret": word, "Tokens__Clients__content__Secret": secrets.token_hex(24),
                 "Tokens__Clients__knowledge__Secret": secrets.token_hex(24)}
        return {**found, "Mail__PublicBaseUrl": "https://edvaniq.example.org/"}, found
    if file == "identity-mail.env":
        hidden = {"Mail__Smtp__Password": word}
        return {**hidden, "Mail__Provider": "Smtp", "Mail__Smtp__Host": NOWHERE, "Mail__Smtp__UserName": "edvaniq@example.org"}, hidden
    if file == "identity-export.env":
        hidden = {"Exports__SigningKey": signing_key()}
        return hidden, hidden
    if file == "web.env":
        return {"BackendToken__ClientSecret": word}, {"BackendToken__ClientSecret": word}
    if file in ("content-token.env", "knowledge-token.env"):
        return {"InternalToken__ClientSecret": word}, {"InternalToken__ClientSecret": word}
    if file == "content-worker.env":
        hidden = {"InternalToken__ClientSecret": word, "Ai__OpenAiCompatible__ApiKey": secrets.token_hex(24)}
        return {**hidden, "Ai__Provider": "OpenAiCompatible", "Ai__OpenAiCompatible__Endpoint": f"https://{NOWHERE}:1/", "Ai__OpenAiCompatible__Model": "none",
                "Ai__Moderation__Model": "none"}, hidden
    if (service := re.fullmatch(r"([a-z]+)\.env", file)):
        name = f"ConnectionStrings__{service.group(1)}db"
        odd = "Nonsense=1;" if broken else ""
        text = f"Server={NOWHERE};Port=1;User ID={service.group(1)};{odd}Password={word};Database={service.group(1)}db"
        return {name: text}, {name: word}
    raise ValueError(f"{file} is new, say here which secrets it holds")


def start(name, service, folder, command=None, broken=False):
    settings, hidden = {}, {}
    files = [value for key, value in service["environment"].items() if key.startswith("ENV_FILE_")]
    if not files:
        raise ValueError(f"{name} names no env file")
    settings.update((key, value or "") for key, value in service["environment"].items() if not key.startswith("ENV_FILE_"))
    for file in files:
        more, secret = settings_of(file, broken)
        settings.update(more)
        hidden.update(secret)
    path = os.path.join(folder, f"{name}.env")
    with open(path, "w", encoding="utf8", newline="\n") as file:
        file.writelines(f"{key}={value}\n" for key, value in settings.items())
    mounts = [part for volume in service.get("volumes", []) for part in ("--tmpfs", f"{volume['target']}:mode=1777")]
    docker("run", "-d", "--name", f"canary-{name}", "--env-file", path, "--read-only", "--tmpfs", "/tmp", *mounts, "--memory", str(service["mem_limit"]),
           "-p", f"{NOWHERE}::8080", "-p", f"{NOWHERE}::8081", service["image"], *(command or service.get("command") or []))
    return hidden


def ask(name, port, method, path, body=None, kind="application/x-www-form-urlencoded"):
    published = docker("port", f"canary-{name}", str(port), check=False).stdout.split()
    if not published:
        return None
    try:
        connection = http.client.HTTPConnection(published[0], timeout=15)
        connection.request(method, path, body, {"Content-Type": kind, "Origin": f"http://{published[0]}"} if body else {})
        answer = connection.getresponse()
        return f"{answer.status} {answer.headers}\n{answer.read().decode('utf8', 'replace')}"
    except (OSError, http.client.HTTPException):
        return None


def talk(name, hidden):
    client = hidden.get("Tokens__Clients__web__Secret", "none")
    login = json.dumps({"name": "nobody", "password": "nothing-at-all"})
    return [answer for answer in (
        ask(name, 8081, "GET", "/health"),
        ask(name, 8080, "GET", "/"),
        ask(name, 8080, "POST", "/connect/token", f"grant_type=client_credentials&client_id=web&client_secret={client}x"),
        ask(name, 8080, "POST", "/connect/token", f"grant_type=password&client_id=web&client_secret={client}&username=nobody&password=nothing-at-all"),
        ask(name, 8080, "POST", "/session/login", login, "application/json")) if answer]


def traceable(value):
    """The longest plain part, JSON and URLs write the other characters differently."""
    return max(re.findall(r"[A-Za-z0-9]+", value), key=len)


def state(name):
    return docker("inspect", "-f", "{{.State.Status}}", f"canary-{name}").stdout.strip()


def main(arguments):
    if len(arguments) != 1:
        print(__doc__)
        return 2
    with open(arguments[0], encoding="utf8") as file:
        services = {name: service for name, service in json.load(file)["services"].items()
                    if OWN.search(service["image"]) and not name.startswith("smoke-")}
    if not services:
        raise ValueError("no process found")

    problems, running = [], {}
    with tempfile.TemporaryDirectory() as folder:
        try:
            for name, service in services.items():
                running[name] = start(name, service, folder, broken=name.endswith("-migrate"))
            running["ai-check"] = start("ai-check", services["content-worker"], folder, ["ai-check"])
            # says its secret on purpose, the search has to find it
            running["loud"] = start("loud", services["web"], folder)
            docker("exec", "canary-loud", "bash", "-c", 'echo "$BackendToken__ClientSecret" > /proc/1/fd/1')

            once = [name for name in running if name.endswith("-migrate") or name == "ai-check"]
            until = time.monotonic() + DEADLINE
            waiting = set(running)
            while waiting and time.monotonic() < until:
                waiting = {name for name in waiting if (state(name) == "running" if name in once or name.endswith("-worker")
                                                        else ask(name, 8081, "GET", "/alive") is None)
                           and not (name.endswith("-worker") and docker("logs", f"canary-{name}").stdout.count("\n") > 1)}
                time.sleep(1)
            problems += [f"{name} did not get far enough within {DEADLINE} s" for name in sorted(waiting)]

            answers = {name: talk(name, hidden) for name, hidden in running.items() if name not in once}
            time.sleep(5)
            leaks = set()
            for name, hidden in running.items():
                logs = docker("logs", f"canary-{name}")
                log = logs.stdout + logs.stderr
                if not log.strip():
                    problems.append(f"{name} logged nothing, so there was nothing to look at")
                shown = {f"{name} shows {key} in {place}" for key, value in hidden.items()
                         for place, text in (("its log", log), ("an answer", "\n".join(answers.get(name, [])))) if traceable(value) in text}
                leaks |= shown
                if name not in once and state(name) != "running":
                    reason = "" if shown else next((line for line in log.splitlines() if line.startswith("Unhandled exception")), "")
                    problems.append(f"{name} stopped, it has to run without its neighbours. {reason}".strip())
            if "loud shows BackendToken__ClientSecret in its log" not in leaks:
                problems.append("the search missed a secret that was logged on purpose")
            problems += sorted(leak for leak in leaks if not leak.startswith("loud "))
        finally:
            for name in [*services, "ai-check", "loud"]:
                docker("rm", "-f", f"canary-{name}", check=False)

    for problem in problems:
        print(problem)
    print(f"{len(problems)} problems, {len(running) - 1} processes started, {sum(map(len, answers.values()))} answers read")
    return 1 if problems else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
