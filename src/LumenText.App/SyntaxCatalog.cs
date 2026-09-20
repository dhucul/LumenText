using System.IO;
using System.Xml;
using System.Xml.Linq;
using ICSharpCode.AvalonEdit.Highlighting;
using ICSharpCode.AvalonEdit.Highlighting.Xshd;

namespace LumenText.App;

/// <summary>Theme-specific definitions and extension detection, shared by opening, Save As and manual language selection.</summary>
internal static class SyntaxCatalog
{
    private static readonly Dictionary<(string Name, bool Dark), IHighlightingDefinition> cache = [];
    private static readonly string[] custom = ["C", "C++", "Assembly"];
    public static IEnumerable<string> Languages => custom.Concat(HighlightingManager.Instance.HighlightingDefinitions.Select(d => d.Name)).Distinct().Order();
    private static readonly Dictionary<string, string> extensions = new(StringComparer.OrdinalIgnoreCase)
    {
        [".c"] = "C", [".h"] = "C++", [".cpp"] = "C++", [".cc"] = "C++", [".cxx"] = "C++", [".c++"] = "C++",
        [".hpp"] = "C++", [".hh"] = "C++", [".hxx"] = "C++", [".ipp"] = "C++", [".inl"] = "C++", [".tpp"] = "C++", [".ixx"] = "C++", [".cppm"] = "C++",
        [".asm"] = "Assembly", [".s"] = "Assembly", [".inc"] = "Assembly", [".nasm"] = "Assembly", [".masm"] = "Assembly", [".gas"] = "Assembly", [".arm"] = "Assembly",
        [".pyw"] = "Python", [".mjs"] = "JavaScript", [".cjs"] = "JavaScript", [".jsx"] = "JavaScript",
        [".htm"] = "HTML", [".xaml"] = "XML", [".csproj"] = "XML", [".props"] = "XML", [".targets"] = "XML", [".svg"] = "XML"
    };
    public static IHighlightingDefinition? Resolve(string? path, string mode, bool dark)
    {
        if (mode == "Plain text") return null;
        string? name = mode == "Automatic" ? null : mode;
        if (mode == "Automatic")
        {
            string extension = Path.GetExtension(path ?? "");
            if (extension == ".C") name = "C++";
            else if (extensions.TryGetValue(extension, out string? mapped)) name = mapped;
            else return HighlightingManager.Instance.GetDefinitionByExtension(extension.ToLowerInvariant());
        }
        if (name is null) return null;
        if (!custom.Contains(name)) return HighlightingManager.Instance.GetDefinition(name);
        if (cache.TryGetValue((name, dark), out var definition)) return definition;
        var xml = BuildDefinition(name, dark);
        using var reader = xml.CreateReader();
        return cache[(name, dark)] = HighlightingLoader.Load(reader, HighlightingManager.Instance);
    }

    private static XDocument BuildDefinition(string name, bool dark)
    {
        XNamespace ns = "http://icsharpcode.net/sharpdevelop/syntaxdefinition/2008";
        var root = new XElement(ns + "SyntaxDefinition", new XAttribute("name", name));
        var colors = new Dictionary<string, (string Dark, string Light)>
        {
            ["Keyword"] = ("#F47067", "#CF222E"), ["Type"] = ("#6CB6FF", "#0550AE"),
            ["Control"] = ("#F47067", "#CF222E"), ["String"] = ("#96D0FF", "#0A3069"),
            ["Number"] = ("#6CB6FF", "#0550AE"), ["Comment"] = ("#9198A1", "#59636E"),
            ["Directive"] = ("#F47067", "#CF222E"), ["Function"] = ("#DCBDFB", "#6639BA"),
            ["Register"] = ("#F69D50", "#953800"), ["Label"] = ("#DCBDFB", "#6639BA")
        };
        foreach (var pair in colors)
            root.Add(new XElement(ns + "Color", new XAttribute("name", pair.Key), new XAttribute("foreground", dark ? pair.Value.Dark : pair.Value.Light)));
        var rules = new XElement(ns + "RuleSet"); root.Add(rules);
        XElement Rule(string color, string pattern) => new(ns + "Rule", new XAttribute("color", color), pattern);
        XElement Span(string color, string start, string end, bool multiline = false, XElement? child = null) => new(ns + "Span",
            new XAttribute("color", color), new XAttribute("multiline", multiline), new XElement(ns + "Begin", start), new XElement(ns + "End", end), child);
        XElement Keywords(string color, string words) => new(ns + "Keywords", new XAttribute("color", color),
            words.Split(' ', StringSplitOptions.RemoveEmptyEntries).Distinct().Select(w => new XElement(ns + "Word", w)));
        XElement Escapes() => new(ns + "RuleSet", Span("String", @"\\", @"."));
        rules.Add(Span("Comment", @"/\*", @"\*/", true));
        rules.Add(Span("Comment", @"//", "$"));
        if (name == "Assembly")
        {
            rules.SetAttributeValue("ignoreCase", true);
            rules.Add(Span("Comment", ";", "$"));
            rules.Add(Rule("Comment", @"^\s*\#.*$"));
        }
        else if (name == "C++")
            rules.Add(Span("String", "R\"\\(", "\\)\"", true));
        rules.Add(Span("String", "\"", "\"", false, Escapes()));
        rules.Add(Span("String", "'", "'", false, Escapes()));
        rules.Add(Rule("Number", @"\b(?:0[xX][0-9a-fA-F]+(?:[uUlL]*)|0[bB][01]+(?:[uUlL]*)|[0-9][0-9a-fA-F]*[hH]\b|\d+(?:\.\d+)?(?:[eE][+\-]?\d+)?[uUlLfF]*)\b"));
        if (name == "Assembly")
        {
            rules.Add(Rule("Directive", @"(?:^\s*|(?&lt;!\w))[%\.](?:section|text|data|bss|rodata|global|globl|extern|include|define|macro|endmacro|if|ifdef|ifndef|else|endif|equ|align|byte|word|long|quad|ascii|asciz|string|type|size|intel_syntax|att_syntax|code32|code64)\b".Replace("&lt;", "<")));
            rules.Add(Rule("Label", @"(?&lt;!\w)[.A-Za-z_?@$][\w.?@$]*(?=:)".Replace("&lt;", "<")));
            rules.Add(Rule("Register", @"(?&lt;!\w)%?(?:(?:r(?:[0-9]|[12][0-9]|3[01])(?:d|w|b)?)|(?:e?[abcd]x)|[abcd][hl]|(?:r|e)?(?:si|di|sp|bp|ip)|[cdefgs]s|(?:[xyz]mm|mm|st|cr|dr|[xwqvd])\d+|lr|pc|sp|rip|rax|rbx|rcx|rdx|rflags|eflags)\b".Replace("&lt;", "<")));
            rules.Add(Keywords("Directive", "section segment ends global extern public include includelib proc endp end entry bits use16 use32 use64 org equ times db dw dd dq dt resb resw resd resq align byte word dword qword tword oword xmmword ymmword zmmword ptr offset near far dup local macro endm assume model stack code data const option"));
            rules.Add(Keywords("Keyword", "mov movzx movsx movsxd movbe lea push pop pusha popa pushf popf pushfq popfq add adc sub sbb inc dec mul imul div idiv neg not and or xor shl shr sal sar rol ror rcl rcr test cmp xchg xadd cmpxchg bswap bt btc btr bts bsf bsr lzcnt tzcnt popcnt nop int int3 into iret syscall sysret sysenter sysexit cpuid rdtsc rdtscp rdmsr wrmsr hlt cli sti cld std clc stc cmc movsb movsw movsd movsq stosb stosw stosd stosq lodsb lodsw lodsd lodsq cmpsb cmpsw cmpsd cmpsq scasb scasw scasd scasq rep repe repne repz repnz lock mfence lfence sfence endbr64 endbr32 fld fst fstp fild fistp fadd fsub fmul fdiv finit fxsave fxrstor emms pxor pand por paddb paddw paddd paddq psubb psubw psubd psubq movaps movups movapd movupd movdqa movdqu movd movq addps addpd addss addsd subps subpd mulps mulpd divps divpd xorps xorpd shufps vaddps vmovaps vmovups vpxor vzeroupper ldr ldrb ldrh ldrsw str strb strh ldp stp adr adrp eor bic mvn cbz cbnz tbz tbnz svc brk dmb dsb isb"));
            rules.Add(Keywords("Control", "call ret retn retf leave enter jmp ja jae jb jbe jc je jg jge jl jle jna jnae jnb jnbe jnc jne jng jnge jnl jnle jno jnp jns jnz jo jp jpe jpo js jz jcxz jecxz jrcxz loop loope loopne loopnz loopz sete setne setz setnz seta setae setb setbe setg setge setl setle cmove cmovne cmovz cmovnz cmova cmovae cmovb cmovbe cmovg cmovge cmovl cmovle b bl bx blx br blr beq bne bgt bge blt ble"));
        }
        else
        {
            rules.Add(Rule("Directive", @"^\s*\#\s*[A-Za-z_]\w*"));
            rules.Add(Keywords("Control", "if else switch case default break continue for while do goto return" + (name == "C++" ? " try catch throw co_await co_return co_yield" : "")));
            rules.Add(Keywords("Type", "void char short int long float double signed unsigned bool wchar_t char8_t char16_t char32_t size_t ptrdiff_t intptr_t uintptr_t int8_t int16_t int32_t int64_t uint8_t uint16_t uint32_t uint64_t"));
            rules.Add(Keywords("Keyword", "auto const enum extern inline register restrict sizeof static struct typedef union volatile _Alignas _Alignof _Atomic _Bool _Complex _Generic _Imaginary _Noreturn _Static_assert _Thread_local alignas alignof static_assert thread_local true false NULL" +
                (name == "C++" ? " class namespace using public private protected virtual override final template typename this new delete operator friend explicit mutable constexpr consteval constinit decltype noexcept nullptr static_cast dynamic_cast reinterpret_cast const_cast typeid concept requires export import module asm and and_eq bitand bitor compl not not_eq or or_eq xor xor_eq" : "")));
            rules.Add(Rule("Function", @"\b[A-Za-z_]\w*(?=\s*\()"));
        }
        return new XDocument(root);
    }
}
