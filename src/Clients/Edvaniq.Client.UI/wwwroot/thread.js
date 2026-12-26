// The drawing next to a page: a thread, a dot and a color field turn into the page's shape.
const N = 360;
const TAU = Math.PI * 2;
// moving on its own for longer would need a pause button, WCAG 2.2.2
const AWAKE_SECONDS = 4.6;
const FALL_ASLEEP_SECONDS = 1.4;
const STEP_SECONDS = 1 / 60;
const NUMBERS = [12, 5, 31, 8, 19, 3, 27];
const WANTED = 4;

const mix = (a, b, t) => a + (b - a) * t;
const clamp = (value, low, high) => Math.max(low, Math.min(high, value));
const smooth = (from, to, x) => {
    const t = clamp((x - from) / (to - from), 0, 1);
    return t * t * (3 - 2 * t);
};

// N points at even distances along a line
function even(points) {
    const lengths = [0];
    for (let i = 1; i < points.length; i++) {
        lengths.push(lengths[i - 1] + Math.hypot(points[i][0] - points[i - 1][0], points[i][1] - points[i - 1][1]));
    }

    const total = lengths[lengths.length - 1];
    const result = [];
    let next = 1;
    for (let i = 0; i < N; i++) {
        const at = total * i / (N - 1);
        while (next < points.length - 1 && lengths[next] < at) {
            next++;
        }

        const t = clamp((at - lengths[next - 1]) / (lengths[next] - lengths[next - 1] || 1), 0, 1);
        result.push([mix(points[next - 1][0], points[next][0], t), mix(points[next - 1][1], points[next][1], t)]);
    }

    return result;
}

// a soft line through a few points
function curve(points) {
    const result = [];
    for (let i = 0; i < points.length - 1; i++) {
        const [a, b, c, d] = [points[i - 1] ?? points[i], points[i], points[i + 1], points[i + 2] ?? points[i + 1]];
        for (let k = 0; k < 24; k++) {
            const t = k / 24;
            const at = n => 0.5 * (2 * b[n] + (c[n] - a[n]) * t + (2 * a[n] - 5 * b[n] + 4 * c[n] - d[n]) * t * t
                + (3 * b[n] - a[n] - 3 * c[n] + d[n]) * t * t * t);
            result.push([at(0), at(1)]);
        }
    }

    result.push(points[points.length - 1]);
    return result;
}

// Each scene: line, dot, field as x, y, radius, and the color of the field
const scenes = {
    // the way through today's blocks
    path({ steps }, w, h) {
        const size = Math.min(w, h);
        const loop = size * 0.17;
        const points = [];
        for (let i = 0; i <= 400; i++) {
            const u = i / 400;
            const angle = TAU * smooth(0.3, 0.7, u);
            points.push([
                mix(w * 0.09, w * 0.91, u) + loop * Math.sin(angle),
                mix(h * 0.72, h * 0.36, u) + Math.sin(u * TAU) * h * 0.05 - loop * (1 - Math.cos(angle)),
            ]);
        }

        const line = even(points);
        const nodes = steps.map((step, i) => ({ step, at: steps.length === 1 ? 0.12 : mix(0.1, 0.9, i / (steps.length - 1)) }));
        const next = nodes.find(node => node.step === 'next');
        const finished = steps.length > 0 && steps.every(step => step === 'done');
        const [x, y] = line[Math.round((next?.at ?? (finished ? 1 : 0)) * (N - 1))];
        return { line, nodes, dot: [x, y], field: [x, y - size * 0.04, size * 0.3], color: finished ? 'sage' : 'clay', pulse: !!next };
    },

    // lines of a text, the dot reads along once
    reading(_, w, h, seconds, calm) {
        const size = Math.min(w, h);
        const [half, gap] = [size * 0.36, size * 0.13];
        const [cx, top] = [w / 2, h / 2 - gap * 2];
        const points = [];
        for (let row = 0; row < 5; row++) {
            const side = row % 2 ? -1 : 1;
            const length = row === 4 ? 0.2 : 1;
            points.push([cx - side * half, top + row * gap], [cx + side * half * (row === 4 ? length - 0.4 : 1), top + row * gap]);
            for (let i = 1; row < 4 && i < 12; i++) {
                const angle = Math.PI * i / 12;
                points.push([cx + side * (half + Math.sin(angle) * gap / 2), top + row * gap + (1 - Math.cos(angle)) * gap / 2]);
            }
        }

        const line = even(points);
        const read = calm ? 1 : smooth(0.5, 4.2, seconds);
        const [x, y] = line[Math.round(read * (N - 1))];
        return { line, dot: [x, y], field: [mix(cx, x, 0.45), mix(h / 2, y, 0.6), size * 0.27], color: 'sky', stiff: true };
    },

    // a linear search, once and only until the value is found
    search(_, w, h, seconds, calm) {
        const cell = Math.min(w / 8, h * 0.3, 74);
        const [left, bottom] = [w / 2 - cell * NUMBERS.length / 2, h / 2 + cell / 2];
        const points = [[left, bottom], [left + NUMBERS.length * cell, bottom]];
        for (let i = NUMBERS.length; i > 0; i--) {
            points.push([left + i * cell, bottom - cell], [left + (i - 1) * cell, bottom - cell], [left + (i - 1) * cell, bottom]);
        }

        const passed = calm ? Infinity : (seconds - 0.8) / 0.68;
        const at = clamp(Math.floor(passed), 0, WANTED);
        const found = passed > WANTED + 0.6;
        const step = calm || at === 0 ? 1 : clamp((passed - at) / 0.6, 0, 1);
        const x = left + (mix(Math.max(0, at - 1), at, smooth(0, 1, step)) + 0.5) * cell;
        return {
            line: even(points),
            dot: [x, bottom - cell - 18 - (at === 0 ? 0 : Math.sin(Math.PI * step) * cell * 0.5)],
            field: [x, bottom - cell / 2, cell * (found ? 0.78 : 0.56)],
            color: found ? 'sage' : 'clay',
            stiff: true,
            cells: { left, bottom, cell, at, found },
        };
    },

    question({ picked }, w, h) {
        const size = Math.min(w, h);
        const [cx, cy, s] = [w / 2, h / 2, size * 0.4];
        const mark = [[-0.46, -0.4], [-0.36, -0.74], [0, -0.92], [0.38, -0.76], [0.48, -0.42], [0.3, -0.12], [0.06, 0.1], [0, 0.42]];
        return {
            line: even(curve(mark.map(([x, y]) => [cx + x * s, cy + y * s]))),
            dot: [cx, cy + s * 0.8],
            field: [cx, cy, size * (picked ? 0.34 : 0.28)],
            color: picked ? 'ocher' : 'lilac',
        };
    },

    right(_, w, h) {
        const size = Math.min(w, h);
        const [cx, cy, s] = [w / 2, h / 2, size * 0.4];
        const end = [cx + s * 0.7, cy - s * 0.52];
        return {
            line: even([[cx - s * 0.62, cy + s * 0.02], [cx - s * 0.16, cy + s * 0.46], end]),
            dot: end,
            field: [cx, cy, size * 0.4],
            color: 'sage',
            burst: true,
        };
    },

    // an arrow back, this one comes again
    wrong(_, w, h) {
        const size = Math.min(w, h);
        const [cx, cy, s] = [w / 2, h / 2, size * 0.4];
        const points = [];
        for (let i = 0; i <= 200; i++) {
            const angle = mix(-0.35, 4.9, i / 200);
            points.push([cx + Math.cos(angle) * s * 0.62, cy + Math.sin(angle) * s * 0.62]);
        }

        const [x, y] = points[200];
        points.push([x - s * 0.2, y - s * 0.2], [x, y], [x - s * 0.2, y + s * 0.2]);
        return { line: even(points), dot: [cx, cy], field: [cx, cy, size * 0.34], color: 'ocher' };
    },

    ring({ percent }, w, h, seconds, calm) {
        const size = Math.min(w, h);
        const [cx, cy, radius] = [w / 2, h / 2, size * 0.39];
        const grown = calm ? 1 : 1 - Math.pow(1 - clamp((seconds - 0.25) / 1.7, 0, 1), 4);
        const points = [];
        for (let i = 0; i <= 200; i++) {
            const angle = -Math.PI / 2 + TAU * Math.max(0.004, percent * grown / 100) * i / 200;
            points.push([cx + Math.cos(angle) * radius, cy + Math.sin(angle) * radius]);
        }

        return {
            line: even(points),
            dot: points[200],
            field: [cx, cy, size * mix(0.14, 0.31, grown)],
            color: 'clay',
            stiff: true,
            ring: radius,
            count: Math.round(percent * grown),
        };
    },

    // how far each topic is, or how long each day
    curve({ values, current, tone }, w, h) {
        const x = i => values.length === 1 ? w / 2 : mix(w * 0.08, w * 0.92, i / (values.length - 1));
        const stars = values.map((value, i) => [x(i), h * 0.84 - h * 0.66 * value / 100]);
        const [left, right] = [[w * 0.08, h * 0.84], [w * 0.92, h * 0.84]];
        const at = stars[clamp(current, 0, values.length - 1)] ?? left;
        const value = values[clamp(current, 0, values.length - 1)] ?? 0;
        return {
            line: even(curve(stars.length > 1 ? stars : [left, ...stars, right])),
            stars,
            dot: at,
            field: [...at, Math.min(w, h) * mix(0.13, 0.3, value / 100)],
            color: tone,
        };
    },

    // a card with a loose end, turned over it mirrors itself
    card({ picked }, w, h) {
        const size = Math.min(w, h);
        const [cx, cy] = [w / 2, h * 0.46];
        const [wide, high, corner] = [size * 0.4, size * 0.26, size * 0.06];
        const [side, tilt] = picked ? [-1, 0.1] : [1, -0.12];
        const points = [[0, high]];
        [[-1, 1], [-1, -1], [1, -1], [1, 1]].forEach(([sx, sy], i) => {
            for (let k = 0; k <= 8; k++) {
                const angle = Math.PI / 2 * (1 + i + k / 8);
                points.push([sx * (wide - corner) + Math.cos(angle) * corner, sy * (high - corner) + Math.sin(angle) * corner]);
            }
        });
        points.push([0, high]);
        const turned = points.map(([x, y]) => [
            cx + side * x * Math.cos(tilt) - y * Math.sin(tilt),
            cy + side * x * Math.sin(tilt) + y * Math.cos(tilt),
        ]);
        const end = turned[turned.length - 1];
        const tail = curve([end, [end[0] + side * size * 0.13, end[1] + size * 0.12], [end[0] + side * size * 0.28, end[1] + size * 0.05],
            [end[0] + side * size * 0.41, end[1] + size * 0.13]]);
        return {
            line: even([...turned, ...tail]),
            dot: picked ? [cx, cy] : tail[tail.length - 1],
            field: [cx, cy, size * (picked ? 0.34 : 0.27)],
            color: picked ? 'ocher' : 'lilac',
        };
    },

    // round and round until it is there
    goal(_, w, h) {
        const size = Math.min(w, h);
        const [cx, cy] = [w / 2, h / 2];
        const points = [];
        for (let i = 0; i <= 400; i++) {
            const u = i / 400;
            const angle = TAU * 2.6 * u - 0.5;
            const radius = size * 0.42 * Math.pow(1 - u, 0.85);
            points.push([cx + Math.cos(angle) * radius, cy + Math.sin(angle) * radius]);
        }

        return { line: even(points), dot: [cx, cy], field: [cx, cy, size * 0.22], color: 'clay' };
    },

    // the way into the account
    key(_, w, h) {
        const size = Math.min(w, h);
        const [bow, tilt] = [size * 0.15, -0.38];
        const points = [];
        for (let i = 0; i <= 120; i++) {
            const angle = TAU * i / 120;
            points.push([Math.cos(angle) * bow - size * 0.2, Math.sin(angle) * bow]);
        }

        [[0.24, 0], [0.24, 0.1], [0.24, 0], [0.37, 0], [0.37, 0.13]].forEach(([x, y]) => points.push([x * size, y * size]));
        const turn = ([x, y]) => [w / 2 + x * Math.cos(tilt) - y * Math.sin(tilt), h / 2 + x * Math.sin(tilt) + y * Math.cos(tilt)];
        const middle = turn([-size * 0.2, 0]);
        return { line: even(points.map(turn)), dot: middle, field: [...middle, size * 0.25], color: 'lilac' };
    },

    // lost the way
    tangle(_, w, h) {
        const size = Math.min(w, h);
        const points = [];
        for (let i = 0; i <= 500; i++) {
            const t = TAU * 0.94 * i / 500;
            points.push([w / 2 + size * 0.38 * Math.sin(3 * t + 0.5), h / 2 + size * 0.28 * Math.sin(4 * t)]);
        }

        return { line: even(points), dot: points[500], field: [w / 2, h / 2, size * 0.22], color: 'ocher' };
    },
};

export function attach(canvas) {
    const g = canvas.getContext('2d');
    const reduced = matchMedia('(prefers-reduced-motion: reduce)');
    const forced = matchMedia('(forced-colors: active)');
    const points = [];
    const dot = { x: 0, y: 0, vx: 0, vy: 0, r: 0 };
    let field = null;
    let shape = null;
    let colors = null;
    let pointer = null;
    let request = 0;
    let last = 0;
    // seconds drawn, a slow or hidden page must not freeze halfway
    let clock = 0;
    let entered = 0;
    let awakeUntil = 0;
    let phase = 0;

    // The tokens of edvaniq.css, the canvas turns every notation into #rrggbb
    function readColors() {
        const style = getComputedStyle(canvas);
        const read = name => {
            g.fillStyle = style.getPropertyValue(name).trim();
            return g.fillStyle;
        };
        const channels = name => [1, 3, 5].map(i => parseInt(read(name).slice(i, i + 2), 16));
        colors = {
            ink: read('--color-ink'),
            paper: read('--color-paper'),
            muted: read('--color-ink-muted'),
            font: style.getPropertyValue('--font-display'),
            small: style.getPropertyValue('--font-body'),
            clay: channels('--color-field-clay'),
            sage: channels('--color-field-sage'),
            ocher: channels('--color-field-ocher'),
            lilac: channels('--color-field-lilac'),
            sky: channels('--color-field-sky'),
        };
    }

    function spring(point, x, y, stiffness, damping, dt) {
        point.vx += (stiffness * (x - point.x) - damping * point.vx) * dt;
        point.vy += (stiffness * (y - point.y) - damping * point.vy) * dt;
        point.x += point.vx * dt;
        point.y += point.vy * dt;
    }

    function circle(x, y, radius) {
        g.beginPath();
        g.arc(x, y, Math.max(0, radius), 0, TAU);
    }

    function stroke(width, alpha = 1) {
        g.strokeStyle = colors.ink;
        g.lineWidth = width;
        g.globalAlpha = alpha;
        g.stroke();
        g.globalAlpha = 1;
    }

    function move(scene, w, h, seconds, sinceStart, dt, calm) {
        if (points.length === 0) {
            scene.line.forEach(([x, y]) => points.push({ x, y, vx: 0, vy: 0 }));
            [dot.x, dot.y] = scene.dot;
        }

        const settled = scene.stiff && seconds > 1.1;
        points.forEach((point, i) => {
            let [x, y] = scene.line[i];
            if (calm) {
                Object.assign(point, { x, y, vx: 0, vy: 0 });
                return;
            }

            if (pointer) {
                const [dx, dy] = [x - pointer[0], y - pointer[1]];
                const distance = Math.hypot(dx, dy) || 1;
                const push = Math.max(0, 1 - distance / 80) * 22;
                x += dx / distance * push;
                y += dy / distance * push;
            }

            // the change runs along the thread like a wave
            const pull = sinceStart <= 0.4 ? 1 : smooth(0, 0.16, seconds - i / N * 0.32);
            spring(point, x, y, (settled ? 420 : 130) * pull, settled ? 38 : 17, dt);
        });

        if (calm) {
            Object.assign(dot, { x: scene.dot[0], y: scene.dot[1], vx: 0, vy: 0, r: 9 });
        } else {
            spring(dot, ...scene.dot, scene.stiff ? 520 : 150, scene.stiff ? 40 : 17, dt);
            dot.r += (9 - dot.r) * Math.min(1, dt * 7);
        }

        const radius = scene.field[2];
        const room = radius * 1.17;
        const target = [clamp(scene.field[0], room, w - room), clamp(scene.field[1], room, h - room)];
        const color = colors[scene.color];
        field ??= { x: target[0], y: target[1], r: 0, color: [...color] };
        const ease = calm ? 1 : Math.min(1, dt * 5.5);
        field.x += (target[0] - field.x) * ease;
        field.y += (target[1] - field.y) * ease;
        field.r += (radius - field.r) * ease;
        field.color = field.color.map((channel, i) => mix(channel, color[i], ease));
    }

    function paint(scene, w, h, seconds, sinceStart, awake, calm) {
        g.beginPath();
        for (let i = 0; i <= 72; i++) {
            const angle = TAU * i / 72;
            const radius = field.r * (1 + 0.07 * Math.sin(2 * angle + phase * 0.5) + 0.05 * Math.sin(3 * angle - phase * 0.7)
                + 0.025 * Math.sin(5 * angle + phase * 0.9));
            g.lineTo(field.x + Math.cos(angle) * radius, field.y + Math.sin(angle) * radius);
        }

        g.closePath();
        g.fillStyle = `rgb(${field.color.map(Math.round).join(',')})`;
        g.fill();

        const shown = calm ? 1 : smooth(0.1, 0.7, seconds);
        scene.stars?.forEach(([x, y]) => {
            g.beginPath();
            g.moveTo(x, Math.min(y + 10, h * 0.94));
            g.lineTo(x, h * 0.94);
            stroke(1, 0.18 * shown);
        });
        if (scene.ring) {
            circle(w / 2, h / 2, scene.ring);
            stroke(2.5, 0.14 * shown);
            g.globalAlpha = shown;
            g.fillStyle = colors.ink;
            g.font = `300 ${Math.round(scene.ring * 0.5)}px ${colors.font}`;
            g.textAlign = 'center';
            g.textBaseline = 'middle';
            g.fillText(`${scene.count} %`, w / 2, h / 2 + 3);
            g.globalAlpha = 1;
        }

        if (scene.cells) {
            const { left, bottom, cell, at, found } = scene.cells;
            const write = (text, x, y, size, color, alpha) => {
                g.globalAlpha = alpha * shown;
                g.fillStyle = color;
                g.font = `500 ${Math.round(size)}px ${colors.small}`;
                g.textAlign = 'center';
                g.textBaseline = 'middle';
                g.fillText(text, x, y);
                g.globalAlpha = 1;
            };
            NUMBERS.forEach((number, i) =>
                write(number, left + (i + 0.5) * cell, bottom - cell / 2 + 1, cell * 0.38, colors.ink, i < at ? 0.38 : 1));
            write(`Gesucht: ${NUMBERS[WANTED]}`, w / 2, bottom - cell * 1.5 - 50, 16, colors.muted, 1);
            write(found ? `Gefunden nach ${WANTED + 1} Vergleichen` : `Vergleich ${at + 1}`,
                w / 2, bottom + cell * 0.45 + 12, 16, found ? colors.ink : colors.muted, 1);
        }

        // on the first page the thread draws itself
        const drawn = calm ? N : Math.max(2, Math.ceil(N * (1 - Math.pow(1 - clamp((sinceStart - 0.15) / 1.5, 0, 1), 3))));
        const swing = scene.cells ? 0 : 1.3;
        const sway = i => [points[i].x + Math.sin(i * 0.034 + phase * 0.9) * swing, points[i].y + Math.cos(i * 0.029 + phase * 0.8) * swing];
        g.beginPath();
        g.moveTo(...sway(0));
        for (let i = 1; i < drawn - 1; i++) {
            const [here, there] = [sway(i), sway(i + 1)];
            g.quadraticCurveTo(...here, (here[0] + there[0]) / 2, (here[1] + there[1]) / 2);
        }

        stroke(2.75);

        scene.nodes?.forEach(({ step, at }, i) => {
            const index = Math.round(at * (N - 1));
            if (step === 'next' || index > drawn) {
                return;
            }

            circle(points[index].x, points[index].y, 8 * (calm ? 1 : smooth(0.1 + i * 0.1, 0.7 + i * 0.1, seconds)));
            g.fillStyle = step === 'done' ? colors.ink : colors.paper;
            g.fill();
            stroke(2.5);
        });

        scene.stars?.forEach(([x, y]) => {
            circle(x, y, 3.5 * shown);
            g.fillStyle = colors.ink;
            g.fill();
        });

        const burst = clamp((seconds - 0.42) / 0.8, 0, 1);
        if (scene.burst && !calm && burst > 0 && burst < 1) {
            const radius = Math.min(w, h) * 0.4;
            const from = radius * (1 + (1 - Math.pow(1 - burst, 3)) * 0.22);
            g.beginPath();
            for (let i = 0; i < 14; i++) {
                const angle = TAU * i / 14 + 0.2;
                const to = from + radius * 0.16 * (1 - burst);
                g.moveTo(w / 2 + Math.cos(angle) * from, h / 2 + Math.sin(angle) * from);
                g.lineTo(w / 2 + Math.cos(angle) * to, h / 2 + Math.sin(angle) * to);
            }

            stroke(2.5, 1 - burst);
        }

        if (scene.pulse && !calm) {
            const beat = phase * 0.55 % 1;
            circle(dot.x, dot.y, dot.r + beat * 20);
            stroke(1.5, (1 - beat) * 0.55 * awake);
        }

        circle(dot.x, dot.y, dot.r);
        g.fillStyle = colors.ink;
        g.fill();
    }

    function frame(now) {
        request = 0;
        const [w, h] = [canvas.clientWidth, canvas.clientHeight];
        if (!shape || !w || !h) {
            return;
        }

        const calm = reduced.matches;
        const density = Math.min(3, devicePixelRatio || 1);
        const [pixelsWide, pixelsHigh] = [Math.round(w * density), Math.round(h * density)];
        if (canvas.width !== pixelsWide || canvas.height !== pixelsHigh) {
            canvas.width = pixelsWide;
            canvas.height = pixelsHigh;
        }

        const passed = clamp(last ? (now - last) / 1000 : STEP_SECONDS, 0.001, 0.1);
        const steps = Math.ceil(passed / STEP_SECONDS);
        last = now;
        let scene;
        let awake;
        for (let i = 0; i < steps; i++) {
            const dt = passed / steps;
            clock += dt;
            awake = calm ? 0 : clamp((awakeUntil - clock) / FALL_ASLEEP_SECONDS, 0, 1);
            phase += dt * awake;
            scene = scenes[shape.kind](shape, w, h, clock - entered, calm);
            move(scene, w, h, clock - entered, clock, dt, calm);
        }

        g.setTransform(density, 0, 0, density, 0, 0);
        g.clearRect(0, 0, w, h);
        g.lineCap = g.lineJoin = 'round';
        paint(scene, w, h, clock - entered, clock, awake, calm);

        canvas.dataset.moving = String(awake > 0);
        if (awake > 0) {
            request = requestAnimationFrame(frame);
        } else {
            last = 0;
        }
    }

    function wake() {
        awakeUntil = clock + AWAKE_SECONDS;
        request ||= requestAnimationFrame(frame);
    }

    function redraw() {
        readColors();
        wake();
    }

    function onPointerMove(event) {
        const box = canvas.getBoundingClientRect();
        pointer = [event.clientX - box.left, event.clientY - box.top];
        wake();
    }

    function onPointerLeave() {
        pointer = null;
        wake();
    }

    const resized = new ResizeObserver(wake);
    resized.observe(canvas);
    canvas.addEventListener('pointermove', onPointerMove);
    canvas.addEventListener('pointerleave', onPointerLeave);
    reduced.addEventListener('change', wake);
    forced.addEventListener('change', redraw);
    // the number in the ring needs its font
    document.fonts.ready.then(wake);

    return {
        show(kind, steps, percent, picked, values, current, tone) {
            // along the same curve only the dot moves on
            const stays = kind === 'curve' && shape?.kind === kind && shape.values.length === values.length;
            shape = scenes[kind] ? { kind, steps, percent, picked, values, current, tone } : null;
            entered = stays ? entered : clock;
            redraw();
        },
        stop() {
            cancelAnimationFrame(request);
            shape = null;
            resized.disconnect();
            canvas.removeEventListener('pointermove', onPointerMove);
            canvas.removeEventListener('pointerleave', onPointerLeave);
            reduced.removeEventListener('change', wake);
            forced.removeEventListener('change', redraw);
        },
    };
}
