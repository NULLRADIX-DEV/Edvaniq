namespace Edvaniq.Client.UI.Markdown;

// The commands a formula may use, any other keeps the whole formula as source text.
internal static class FormulaSymbols
{
    public static readonly Dictionary<string, FormulaNode> Letters = new()
    {
        ["alpha"] = Letter("α", "Alpha"),
        ["beta"] = Letter("β", "Beta"),
        ["gamma"] = Letter("γ", "Gamma"),
        ["delta"] = Letter("δ", "Delta"),
        ["epsilon"] = Letter("ϵ", "Epsilon"),
        ["varepsilon"] = Letter("ε", "Epsilon"),
        ["zeta"] = Letter("ζ", "Zeta"),
        ["eta"] = Letter("η", "Eta"),
        ["theta"] = Letter("θ", "Theta"),
        ["vartheta"] = Letter("ϑ", "Theta"),
        ["iota"] = Letter("ι", "Iota"),
        ["kappa"] = Letter("κ", "Kappa"),
        ["lambda"] = Letter("λ", "Lambda"),
        ["mu"] = Letter("μ", "My"),
        ["nu"] = Letter("ν", "Ny"),
        ["xi"] = Letter("ξ", "Xi"),
        ["pi"] = Letter("π", "Pi"),
        ["rho"] = Letter("ρ", "Rho"),
        ["sigma"] = Letter("σ", "Sigma"),
        ["tau"] = Letter("τ", "Tau"),
        ["upsilon"] = Letter("υ", "Ypsilon"),
        ["phi"] = Letter("ϕ", "Phi"),
        ["varphi"] = Letter("φ", "Phi"),
        ["chi"] = Letter("χ", "Chi"),
        ["psi"] = Letter("ψ", "Psi"),
        ["omega"] = Letter("ω", "Omega"),
        ["Gamma"] = Capital("Γ", "Gamma"),
        ["Delta"] = Capital("Δ", "Delta"),
        ["Theta"] = Capital("Θ", "Theta"),
        ["Lambda"] = Capital("Λ", "Lambda"),
        ["Xi"] = Capital("Ξ", "Xi"),
        ["Pi"] = Capital("Π", "Pi"),
        ["Sigma"] = Capital("Σ", "Sigma"),
        ["Phi"] = Capital("Φ", "Phi"),
        ["Psi"] = Capital("Ψ", "Psi"),
        ["Omega"] = Capital("Ω", "Omega"),
        ["infty"] = Letter("∞", "unendlich"),
    };

    public static readonly Dictionary<string, FormulaNode> Operators = new()
    {
        ["+"] = Sign("+", "plus"),
        ["-"] = Sign("−", "minus"),
        ["*"] = Sign("∗", "mal"),
        ["/"] = Sign("/", "geteilt durch"),
        [":"] = Sign(":", "zu"),
        ["="] = Sign("=", "gleich"),
        ["<"] = Sign("<", "kleiner als"),
        [">"] = Sign(">", "größer als"),
        ["!"] = Sign("!", "Fakultät", 0.4),
        [","] = Sign(",", ",", 0.4),
        [";"] = Sign(";", ";", 0.4),
        ["."] = Sign(".", ".", 0.4),
        ["cdot"] = Sign("⋅", "mal"),
        ["times"] = Sign("×", "mal"),
        ["div"] = Sign("÷", "geteilt durch"),
        ["pm"] = Sign("±", "plus minus"),
        ["mp"] = Sign("∓", "minus plus"),
        ["circ"] = Sign("∘", "Kringel"),
        ["le"] = Sign("≤", "kleiner oder gleich"),
        ["ge"] = Sign("≥", "größer oder gleich"),
        ["ne"] = Sign("≠", "ungleich"),
        ["ll"] = Sign("≪", "viel kleiner als"),
        ["gg"] = Sign("≫", "viel größer als"),
        ["approx"] = Sign("≈", "ungefähr gleich"),
        ["equiv"] = Sign("≡", "identisch mit"),
        ["sim"] = Sign("∼", "ähnlich zu"),
        ["propto"] = Sign("∝", "proportional zu"),
        ["in"] = Sign("∈", "Element von"),
        ["notin"] = Sign("∉", "nicht Element von"),
        ["to"] = Sign("→", "gegen"),
        ["leftarrow"] = Sign("←", "Pfeil nach links"),
        ["leftrightarrow"] = Sign("↔", "Pfeil in beide Richtungen"),
        ["Rightarrow"] = Sign("⇒", "daraus folgt"),
        ["Leftarrow"] = Sign("⇐", "folgt aus"),
        ["Leftrightarrow"] = Sign("⇔", "genau dann, wenn"),
        ["rightleftharpoons"] = Sign("⇌", "im Gleichgewicht mit"),
        ["ldots"] = Sign("…", "und so weiter", 1),
        ["cdots"] = Sign("⋯", "und so weiter"),
        ["%"] = Sign("%", "Prozent", 0.8),
        ["$"] = Sign("$", "Dollar", 0.6),
    };

    public static readonly Dictionary<string, FormulaNode> Delimiters = new()
    {
        ["("] = Sign("(", "Klammer auf", 0.4),
        [")"] = Sign(")", "Klammer zu", 0.4),
        ["["] = Sign("[", "eckige Klammer auf", 0.4),
        ["]"] = Sign("]", "eckige Klammer zu", 0.4),
        ["{"] = Sign("{", "geschweifte Klammer auf", 0.5),
        ["}"] = Sign("}", "geschweifte Klammer zu", 0.5),
        ["|"] = Sign("|", "senkrechter Strich", 0.3),
    };

    public static readonly Dictionary<string, FormulaNode> Functions = new()
    {
        ["sin"] = Function("sin", "Sinus"),
        ["cos"] = Function("cos", "Kosinus"),
        ["tan"] = Function("tan", "Tangens"),
        ["cot"] = Function("cot", "Kotangens"),
        ["arcsin"] = Function("arcsin", "Arkussinus"),
        ["arccos"] = Function("arccos", "Arkuskosinus"),
        ["arctan"] = Function("arctan", "Arkustangens"),
        ["sinh"] = Function("sinh", "Sinus hyperbolicus"),
        ["cosh"] = Function("cosh", "Kosinus hyperbolicus"),
        ["tanh"] = Function("tanh", "Tangens hyperbolicus"),
        ["ln"] = Function("ln", "natürlicher Logarithmus"),
        ["log"] = Function("log", "Logarithmus"),
        ["lg"] = Function("lg", "Zehnerlogarithmus"),
        ["exp"] = Function("exp", "Exponentialfunktion"),
    };

    public static readonly Dictionary<string, FormulaNode> Limits = new()
    {
        ["sum"] = Sign("∑", "Summe"),
        ["prod"] = Sign("∏", "Produkt"),
        ["lim"] = Function("lim", "Grenzwert"),
        ["min"] = Function("min", "Minimum"),
        ["max"] = Function("max", "Maximum"),
    };

    public static readonly FormulaNode Integral = Sign("∫", "Integral");

    public static readonly Dictionary<string, FormulaNode> Spaces = new()
    {
        [" "] = FormulaNode.Space("0.25em"),
        [","] = FormulaNode.Space("0.1667em"),
        [":"] = FormulaNode.Space("0.2222em"),
        [";"] = FormulaNode.Space("0.2778em"),
        ["quad"] = FormulaNode.Space("1em"),
        ["qquad"] = FormulaNode.Space("2em"),
    };

    // Second names of the same sign
    private static readonly Dictionary<string, string> Aliases = new()
    {
        ["leq"] = "le",
        ["geq"] = "ge",
        ["neq"] = "ne",
        ["rightarrow"] = "to",
        ["longrightarrow"] = "to",
        ["implies"] = "Rightarrow",
        ["iff"] = "Leftrightarrow",
        ["dots"] = "ldots",
    };

    // The signs of the tables above, typed as they are, like ≤ or π
    private static readonly Dictionary<string, FormulaNode> Typed =
        new[] { Letters, Operators }.SelectMany(table => table.Values)
            .Append(Sign("·", "mal"))
            .Append(Letter("°", "Grad"))
            .Append(Letter("€", "Euro"))
            .Where(node => node.Text is not ("%" or "$"))
            .GroupBy(node => node.Text!)
            .ToDictionary(group => group.Key, group => group.First());

    public static string NameOf(string command) => Aliases.GetValueOrDefault(command, command);

    public static FormulaNode? Of(char sign) =>
        Operators.TryGetValue(sign.ToString(), out var found) && sign is not ('%' or '$') ? found
        : sign is '(' or ')' or '[' or ']' or '|' ? Fixed(Delimiters[sign.ToString()])
        : Typed.GetValueOrDefault(sign.ToString());

    // Keeps its size next to a fraction, only \left and \right grow
    public static FormulaNode Fixed(FormulaNode delimiter) => delimiter with { Attribute = ("stretchy", "false") };

    private static FormulaNode Letter(string text, string spoken) => FormulaNode.Leaf("mi", text, spoken);

    private static FormulaNode Capital(string text, string spoken) => Letter(text, spoken) with { Attribute = ("mathvariant", "normal") };

    private static FormulaNode Sign(string text, string spoken, double width = 1.3) => FormulaNode.Leaf("mo", text, spoken, width);

    private static FormulaNode Function(string text, string spoken) => FormulaNode.Leaf("mi", text, spoken);
}