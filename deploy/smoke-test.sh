#!/usr/bin/env bash
# Checks a fresh deploy from outside, the workflow Deploy rolls back by itself when this fails.
set -euo pipefail

base=${SMOKE_BASE_URL:-https://edvaniq.nullradix.de}
tries=${SMOKE_TRIES:-6}
limit=${SMOKE_LIMIT:-240}

# a hanging app must leave the workflow enough time to roll back
if [[ -z ${SMOKE_WORK:-} ]]; then
  work=$(mktemp -d)
  trap 'rm -rf "$work"' EXIT
  code=0
  SMOKE_WORK=$work timeout --kill-after=5 "$limit" bash "$0" || code=$?
  if (( code == 124 || code == 137 )); then
    echo "::error::Smoke test stopped after $limit s, last step: $(cat "$work/step" 2> /dev/null || echo start)"
    exit 1
  fi
  exit "$code"
fi
work=$SMOKE_WORK

check() {
  local status
  echo "page and ping" > "$work/step"
  status=$(curl -sS -o "$work/page" -w '%{http_code}' --max-time 15 "$base/") || return 1
  [[ $status == 200 ]] || { echo "GET / answered $status"; return 1; }
  grep -q '_framework/blazor.web.js' "$work/page" || { echo "GET / has no Blazor shell"; return 1; }

  status=$(curl -sS -c "$work/cookies" -o /dev/null -w '%{http_code}' --max-time 15 -X POST "$base/session") || return 1
  [[ $status == 204 ]] || { echo "POST /session answered $status"; return 1; }

  status=$(curl -sS -b "$work/cookies" -o "$work/ping" -w '%{http_code}' --max-time 20 -X POST "$base/api/planning/ping") || return 1
  [[ $status == 200 ]] || { echo "POST /api/planning/ping answered $status: $(head -c 300 "$work/ping")"; return 1; }
  python3 - "$work/ping" << 'PY' || return 1
import json
import sys

ping = json.load(open(sys.argv[1]))
if not (isinstance(ping.get("id"), int) and ping["id"] > 0 and isinstance(ping.get("pingedAt"), str)):
    sys.exit(f"The ping came back without the value from the database: {ping}")
print(f"Ping {ping['id']}, stored at {ping['pingedAt']}")
PY
}

# The password only comes from the environment, never as an argument.
walkthrough() {
  python3 - "$base" "$work/step" << 'PY'
import http.cookiejar
import json
import os
import sys
import time
import urllib.error
import urllib.request

base = sys.argv[1]
account = os.environ.get("SMOKE_ACCOUNT", "")
password = os.environ.get("SMOKE_PASSWORD", "")
started = time.monotonic()
deadline = started + 180
opener = urllib.request.build_opener(urllib.request.HTTPCookieProcessor(http.cookiejar.CookieJar()))
# The text of FlowSteps in the event flow tests: with the simulated AI every topic of it gets questions.
text = """# Photosynthese
## Lichtreaktion
Licht spaltet Wasser.

## Calvin-Zyklus
CO2 wird zu Zucker.

# Zellatmung
Zucker wird zu Energie.
"""


class Failed(Exception):
    pass


def call(method, path, body=None):
    data = None if body is None else json.dumps(body).encode()
    request = urllib.request.Request(base + path, data=data, method=method)
    if data is not None:
        request.add_header("Content-Type", "application/json")
    try:
        with opener.open(request, timeout=20) as response:
            raw = response.read()
            return response.status, json.loads(raw) if raw else None
    except urllib.error.HTTPError as error:
        return error.code, reason(error.read())


# the log is public, only the title, the trace id and the names of the wrong fields go in
def reason(raw):
    try:
        problem = json.loads(raw)
        fields = f", fields {sorted(problem['errors'])}" if problem.get("errors") else ""
        return f"{problem.get('title')} (trace {problem.get('traceId')}{fields})"
    except (ValueError, AttributeError, TypeError):
        return "no problem in the body"


def unexpected(method, path, code, answer):
    return Failed(f"{method} {path} answered {code}" + (f": {answer}" if code >= 400 else ""))


def expect(step, method, path, status, body=None):
    code, answer = call(method, path, body)
    if code != status:
        raise unexpected(method, path, code, answer)
    return answer


# 502 and 503 mean a service is still starting after the deploy
def ask(method, path, body=None, statuses=(200,)):
    while True:
        code, answer = call(method, path, body)
        if code in statuses:
            return code, answer
        if code not in (502, 503) or time.monotonic() > deadline:
            raise unexpected(method, path, code, answer)
        time.sleep(2)


def wait(step, probe, interval=2):
    while True:
        result = probe()
        if result is not None:
            return result
        if time.monotonic() > deadline:
            raise Failed("no result within the time limit")
        time.sleep(interval)


def learn_blocks(plan):
    return [block for block in plan["blocks"] if block["kind"] == "learn"]


def minutes_and_place(plan, topic):
    blocks = learn_blocks(plan)
    places = [index for index, block in enumerate(blocks) if block["topicId"] == topic]
    return sum(block["minutes"] for block in blocks if block["topicId"] == topic), places[0] if places else len(blocks)


steps = ["login", "goal", "paste", "analysis", "topics", "plan", "question", "answer", "mastery", "replanned",
         "session", "check", "complete", "result", "mistake card", "due cards", "review", "reviewed"]
step = steps[0]


def go(name):
    global step
    step = name
    with open(sys.argv[2], "w", encoding="utf-8") as file:
        file.write(name)
    print(f"Walkthrough step {steps.index(name) + 1}/{len(steps)}: {name} ({time.monotonic() - started:.0f} s)", flush=True)


def today():
    return expect(step, "GET", "/api/planning/plan/today", 200)


# plans of two study days don't compare, a part that crosses 04:00 gets one more run
def within_one_day(part):
    for _ in range(2):
        day = today()["studyDay"]
        problem = None
        try:
            part()
        except Failed as failure:
            problem = failure
        try:
            crossed = today()["studyDay"] != day
        except Failed as failure:
            raise problem or failure
        if not crossed:
            if problem:
                raise problem
            return
        print("The study day changed on the way", flush=True)
    raise Failed("the study day changed twice")


# every other option of the simulated AI is right, SimulatedDistractorTests keeps this list alike
distractors = ["Nichts aus dem Material", "Ein Thema außerhalb des Materials", "Gar kein Thema"]


def answer_right(attempt):
    right = [index for index, option in enumerate(attempt["options"]) if option not in distractors]
    if not right:
        raise Failed(f"no option of the {attempt['type']} question is right, it has {len(attempt['options'])}")
    choice = {"options": right} if attempt["type"] == "multipleChoice" else {"option": right[0]}
    graded = expect(step, "POST", f"/api/assessment/attempts/{attempt['id']}/answer", 200, {**choice, "responseTimeMs": 5000})
    if not graded["correct"]:
        raise Failed(f"the {attempt['type']} answer {choice} was not right")


def answer_and_replan():
    go("plan")

    def first_plan():
        plan = today()
        learn = [block for block in learn_blocks(plan) if block["topicId"] in topics]
        return plan if plan.get("masteryAvailable") and learn else None

    before = wait(step, first_plan)
    if any(block["learningGoalId"] != goal for block in before["blocks"]):
        raise Failed("the plan has blocks of another learning goal")
    candidates = list(dict.fromkeys(block["topicId"] for block in learn_blocks(before) if block["topicId"] in topics))[:3]

    go("question")

    # 409 means no questions for the topic yet. One that stays without any for 40 s makes way for the next learn block.
    attempt = None
    for topic in candidates:
        until = min(deadline, time.monotonic() + 40)
        while attempt is None and time.monotonic() < until:
            code, answer = call("POST", "/api/assessment/attempts", {"topicId": topic})
            if code == 201:
                attempt = answer
            elif code == 409:
                time.sleep(2)
            else:
                raise unexpected("POST", "/api/assessment/attempts", code, answer)
        if attempt is not None:
            break
    if attempt is None:
        plan = today()
        raise Failed(
            f"no question for any of {len(candidates)} learn block topics of {len(topics)}, "
            f"notReadyTopicIds {plan.get('notReadyTopicIds')}")

    go("answer")
    answer_right(attempt)
    answered.add(topic)

    go("mastery")

    def recorded():
        mastery = expect(step, "GET", "/api/learningengine/mastery", 200)
        entry = next((item for item in mastery["topics"] if item["topicId"] == topic), None)
        return entry if entry and entry.get("lastAnswerId") == attempt["id"] else None

    wait(step, recorded, interval=0.5)

    go("replanned")
    minutes, place = minutes_and_place(before, topic)

    def moved_back():
        plan = today()
        if plan["studyDay"] != before["studyDay"]:
            raise Failed("the study day changed")
        after_minutes, after_place = minutes_and_place(plan, topic)
        return True if after_minutes < minutes or after_place > place else None

    wait(step, moved_back, interval=1)


def session_to_result():
    go("session")
    started = {}

    # 404 when the plan just changed, the next round reads the new one
    def start():
        plan = today()
        if not (plan["masteryAvailable"] and plan["questionPoolsAvailable"]):
            return None
        open_blocks = [block for block in learn_blocks(plan) if block["topicId"] in topics and not block["done"]]
        if not open_blocks:
            return None
        # a topic without an answer yet has the most room to rise
        block = next((block for block in open_blocks if block["topicId"] not in answered), open_blocks[0])
        code, answer = call("POST", "/api/planning/sessions", {"blockId": block["id"]})
        if code == 201:
            started["block"] = block
            return answer
        if code == 200:
            expect(step, "POST", f"/api/planning/sessions/{answer['id']}/abort", 200)
        elif code != 404:
            raise unexpected("POST", "/api/planning/sessions", code, answer)
        return None

    session = wait(step, start)
    block = started["block"]
    topic = block["topicId"]
    path = f"/api/planning/sessions/{session['id']}"

    go("check")

    def check_questions():
        check = expect(step, "POST", "/api/assessment/check-questions", 200, {"topicId": topic, "sessionId": session["id"]})
        return check["questions"] if check["status"] == "ready" else None

    questions = wait(step, check_questions)
    if not questions:
        raise Failed("ready without a single question")
    for question in questions:
        answer_right(question)

    go("complete")
    expect(step, "POST", f"{path}/advance", 200, {"step": len(session["steps"]) - 1})
    outcome = expect(step, "POST", f"{path}/complete", 200)["outcome"]
    if outcome != "completed":
        raise Failed(f"the session is {outcome}")

    go("result")

    # 503 or incomplete until every answer arrived
    def complete_result():
        code, answer = call("GET", f"{path}/result")
        if code not in (200, 503):
            raise unexpected("GET", f"{path}/result", code, answer)
        return answer if code == 200 and answer["complete"] else None

    result = wait(step, complete_result, interval=1)
    if result["outcome"] != "completed" or result["wrong"] or result["answered"] != result["correct"] or result["correct"] < len(questions):
        raise Failed(f"{len(questions)} right answers became {result}")
    change = next((item for item in result["topics"] if item["topicId"] == topic), None)
    if not change or not change["before"] or not change["after"] or change["after"]["mastery"] <= change["before"]["mastery"]:
        raise Failed(f"the mastery did not rise: {change}")
    if not any(item["id"] == block["id"] and item["done"] for item in today()["blocks"]):
        raise Failed("the block of the session is not done in today's plan")
    introduced.append(topic)


# null while Flashcards is still waking up after the deploy
def due_cards(wanted):
    last = None

    def reached():
        nonlocal last
        last = ask("GET", "/api/planning/plan/today")[1]["dueCards"]
        return last if last is not None and wanted(last) else None

    try:
        return wait(step, reached, interval=1)
    except Failed as failure:
        raise Failed(f"{failure}, the plan has {last} due cards")


# can run twice around 04:00 and only counts from what is there now
def cards_and_review():
    go("mistake card")
    before = due_cards(lambda count: count > 0)
    attempt = ask("POST", "/api/assessment/attempts", {"topicId": introduced[-1]}, statuses=(201,))[1]
    graded = ask("POST", f"/api/assessment/attempts/{attempt['id']}/answer", {"showSolution": True, "responseTimeMs": 5000})[1]
    if graded["correct"]:
        raise Failed("a shown solution counts as right")

    mistake = ask("POST", "/api/flashcards/cards/from-answer", {"answerId": attempt["id"]}, statuses=(200, 201))[1]["card"]

    go("due cards")
    due_cards(lambda count: count > before)

    # a new account has no review block on its first day, the bonus review takes the same cards
    go("review")

    def start():
        code, session = ask("POST", "/api/planning/sessions/bonus", statuses=(200, 201))
        if code == 200:
            ask("POST", f"/api/planning/sessions/{session['id']}/abort")
        return session if code == 201 else None

    session = wait(step, start)
    path = f"/api/planning/sessions/{session['id']}"
    review = session["review"]

    def with_cards():
        nonlocal review
        if review["cards"]:
            return review["cards"]
        if "cards" not in review["missing"]:
            raise Failed("the review has no cards")
        review = ask("POST", f"{path}/review")[1]["review"]
        return review["cards"]

    wanted = wait(step, with_cards)
    query = "&".join([f"limit={wanted['limit']}", f"sessionId={session['id']}"] + [f"topicId={topic}" for topic in wanted["topicIds"]])
    cards = ask("GET", f"/api/flashcards/cards/today?{query}")[1]["cards"]
    if not any(card["id"] == mistake["id"] for card in cards):
        raise Failed(f"the mistake card is missing among the {len(cards)} cards of the review")
    rated = [card for card in cards if card["id"] != mistake["id"]][:2] + [mistake]
    for card in rated:
        last = ask("POST", f"/api/flashcards/cards/{card['id']}/reviews", {
            "number": card["nextReviewNumber"], "rating": "good", "responseTimeMs": 5000, "sessionId": session["id"]})[1]
    ask("POST", f"{path}/advance", {"step": len(session["steps"]) - 1})
    ask("POST", f"{path}/complete")

    go("reviewed")
    topics_of_review = "&".join(f"topicId={topic}" for topic in wanted["topicIds"])
    still_due = {card["id"] for card in ask("GET", f"/api/flashcards/cards/today?limit=100&{topics_of_review}")[1]["cards"]}
    again = [card for card in rated if card["id"] in still_due]
    if again:
        raise Failed(f"{len(again)} of {len(rated)} rated cards are still due")

    def counted():
        mastery = ask("GET", "/api/learningengine/mastery")[1]
        return True if any(item["lastAnswerId"] == last["id"] for item in mastery["topics"]) else None

    wait(step, counted, interval=1)

    def result():
        answer = ask("GET", f"{path}/result")[1]
        return answer if answer["cards"] is not None else None

    reviewed = wait(step, result, interval=1)["cards"]
    if reviewed != len(rated):
        raise Failed(f"{len(rated)} rated cards became {reviewed} in the result")


answered = set()
introduced = []


# The walkthrough runs on the simulated AI, an outage of the real one is no reason to fail
def report_provider():
    try:
        code, answer = call("GET", "/api/content/ai/provider")
        state, since = (answer["state"], answer["since"]) if code == 200 else ("Unknown", None)
    except Exception:
        state, since = "Unknown", None
    if state == "Reachable":
        print("KI-Anbieter erreichbar")
        return
    since = f"{str(since)[:16].replace('T', ' ')} UTC"
    line = {
        "Unreachable": f"KI-Anbieter nicht erreichbar seit {since}",
        "Refused": f"KI-Anbieter lehnt unseren Zugang ab seit {since}, bitte die KI-Einstellungen auf dem Server ansehen",
    }.get(state, "Zustand des KI-Anbieters unbekannt")
    print(f"::warning::{line}")
    summary = os.environ.get("GITHUB_STEP_SUMMARY")
    if summary:
        with open(summary, "a", encoding="utf-8") as file:
            file.write(line + "\n\n")


try:
    if not account or not password:
        raise Failed("no smoke account, the workflow did not prepare one")

    go("login")
    expect(step, "POST", "/session/login", 204, {"name": account, "password": password})

    go("goal")
    goal = ask("POST", "/api/planning/learning-goals", {"kind": "FreeLearning", "name": "Durchstich"}, statuses=(201,))[1]["id"]

    go("paste")
    document = expect(step, "POST", "/api/content/documents", 201, {
        "title": "Durchstich", "text": text, "learningGoalId": goal, "confirmation": "material-1"})["id"]

    go("analysis")

    def analysed():
        listed = expect(step, "GET", "/api/content/documents", 200)
        mine = next((item for item in listed if item["id"] == document), None)
        if mine is None:
            raise Failed("the document is missing from the list")
        if mine["status"] == "Failed":
            raise Failed(f"the analysis failed: {mine.get('failureReason')}")
        return True if mine["status"] == "Ready" else None

    wait(step, analysed)

    go("topics")

    def topics_of_document():
        tree = expect(step, "GET", "/api/knowledge/topics", 200)
        ids = [topic["id"] for topic in tree if topic.get("documentId") == document]
        ids += [sub["id"] for topic in tree for sub in topic.get("subtopics", []) if sub.get("documentId") == document]
        return ids or None

    topics = wait(step, topics_of_document)

    within_one_day(answer_and_replan)
    within_one_day(session_to_result)
    within_one_day(cards_and_review)
    report_provider()
    print(f"Walkthrough took {time.monotonic() - started:.0f} s")
    print("Walkthrough passed")
except Failed as failure:
    if step != "login":
        report_provider()
    print(f"::error::Walkthrough failed at step {steps.index(step) + 1}/{len(steps)} ({step}): {failure}")
    sys.exit(1)
except Exception as error:
    if step != "login":
        report_provider()
    print(f"::error::Walkthrough failed at step {steps.index(step) + 1}/{len(steps)} ({step}): {type(error).__name__}: {error}")
    sys.exit(1)
PY
}

for try in $(seq 1 "$tries"); do
  if check; then
    echo "Smoke test passed against $base"
    walkthrough
    exit 0
  fi
  if (( try < tries )); then
    sleep 10
  fi
done
echo "::error::Smoke test failed against $base after $tries tries"
exit 1