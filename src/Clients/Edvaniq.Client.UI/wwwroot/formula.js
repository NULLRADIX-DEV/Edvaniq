// Blazor before .NET 11 creates MathML as plain HTML elements, drop this file with that update.
const mathml = 'http://www.w3.org/1998/Math/MathML';
const tags = new Set(['mrow', 'mi', 'mn', 'mo', 'mtext', 'mspace', 'mfrac', 'msqrt', 'mroot', 'msub', 'msup', 'msubsup', 'munder', 'mover', 'munderover']);
const attributes = {
    mathvariant: ['normal'],
    stretchy: ['false'],
    width: ['0.1667em', '0.2222em', '0.25em', '0.2778em', '1em', '2em'],
};

function build([tag, values, ...children]) {
    if (!tags.has(tag)) {
        throw new Error('unknown formula element');
    }

    const element = document.createElementNS(mathml, tag);
    for (const [name, value] of Object.entries(values)) {
        if (Object.hasOwn(attributes, name) && attributes[name].includes(value)) {
            element.setAttribute(name, value);
        }
    }

    element.append(...children.map(child => typeof child === 'string' ? document.createTextNode(child) : build(child)));
    return element;
}

class MathFormula extends HTMLElement {
    static observedAttributes = ['data-formula', 'data-display'];

    #root = this.attachShadow({ mode: 'open' });

    attributeChangedCallback() {
        try {
            const math = document.createElementNS(mathml, 'math');
            math.setAttribute('display', this.dataset.display === 'block' ? 'block' : 'inline');
            math.setAttribute('part', 'formula');
            math.append(build(JSON.parse(this.dataset.formula)));
            this.#root.replaceChildren(math);
        } catch {
            // the slot shows the source text
            this.#root.replaceChildren(document.createElement('slot'));
        }
    }
}

if (!customElements.get('math-formula')) {
    customElements.define('math-formula', MathFormula);
}