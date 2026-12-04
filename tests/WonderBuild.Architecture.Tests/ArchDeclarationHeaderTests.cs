using WonderBuild.Architecture;
using WonderBuild.Architecture.Anchors;
using WonderBuild.Core.Ipc;

namespace WonderBuild.Architecture.Tests;

/// <summary>
/// <see cref="ArchSymbolUtilities.ExtractDeclarationHeader"/> is language-agnostic: for headers from many languages
/// (single- and multi-line) it reads exactly the declaration, so a body-only edit keeps the signature hash and a
/// signature edit changes it.
/// </summary>
public sealed class ArchDeclarationHeaderTests
{
    /// <param name="Text">The symbol's source; the symbol spans every line.</param>
    /// <param name="BodyEdit">A body-only edit (old, new), or null when the sample has no body.</param>
    /// <param name="SignatureEdit">A signature edit (old, new).</param>
    private sealed record Sample(
        string Text, string Kind, string Header, (string Old, string New)? BodyEdit, (string Old, string New) SignatureEdit);

    private static readonly Dictionary<string, Sample> Samples = new()
    {
        ["csharp: base list on the next line"] = new(
            "public class Foo :\n    IBar\n{\n    public void Run() { Do(); }\n}",
            "class", "public class Foo : IBar", ("Do();", "Do2();"), ("IBar", "IBaz")),
        ["csharp: jagged arrays"] = new(
            "public int[][] Grid(int[][] cells)\n{\n    return cells;\n}",
            "method", "public int[][] Grid(int[][] cells)", ("return cells;", "return null;"), ("int[][] cells", "int[] cells")),
        ["csharp: attributes before the declaration"] = new(
            "[HttpGet(\"items/{id}\")]\n[Obsolete] public Item Get([FromRoute] int id)\n{\n    return _repo.Find(id);\n}",
            "method", "public Item Get([FromRoute] int id)", ("Find(id)", "Find(id + 1)"), ("int id", "long id")),
        ["csharp: multi-line parameters with an attribute"] = new(
            "public void Save(\n    [NotNull] Order order,\n    CancellationToken ct)\n{\n    _db.Add(order);\n}",
            "method", "public void Save( [NotNull] Order order, CancellationToken ct)", ("_db.Add(order);", "_db.Remove(order);"), ("Order order", "Order draft")),
        ["typescript: return type on the next line"] = new(
            "export async function load(id: number):\n    Promise<User> {\n    return fetchUser(id);\n}",
            "function", "export async function load(id: number): Promise<User>", ("fetchUser(id)", "fetchUser(id + 1)"), ("Promise<User>", "Promise<Admin>")),
        ["typescript: destructured tuple parameter"] = new(
            "function pair([a, b]: [number, string]): string {\n    return `${a}${b}`;\n}",
            "function", "function pair([a, b]: [number, string]): string", ("${a}${b}", "${b}${a}"), ("[a, b]", "[a, c]")),
        ["typescript: index signature"] = new(
            "    [key: string]: number;",
            "property", "[key: string]: number", null, ("key: string", "key: symbol")),
        ["typescript: computed method name"] = new(
            "    [Symbol.iterator]() {\n        return this.items.values();\n    }",
            "method", "[Symbol.iterator]()", ("values()", "keys()"), ("Symbol.iterator", "Symbol.asyncIterator")),
        ["typescript: multi-line decorator"] = new(
            "@Component({\n    selector: 'app-root',\n})\nexport class AppComponent {\n    title = 'app';\n}",
            "class", "export class AppComponent", ("'app'", "'other'"), ("AppComponent", "RootComponent")),
        ["python: def"] = new(
            "def run(self, count: int) -> int:\n    return {count: 1}",
            "method", "def run(self, count: int) -> int:", ("{count: 1}", "{count: 2}"), ("count: int", "count: float")),
        ["python: decorated multi-line async def"] = new(
            "@retry(\n    times=3,\n)\nasync def fetch(\n    url: str,\n    timeout: float = 1.0,\n) -> bytes:\n    return b'{}'",
            "function", "async def fetch( url: str, timeout: float = 1.0, ) -> bytes:", ("b'{}'", "b'[]'"), ("url: str", "url: bytes")),
        ["python: class"] = new(
            "class Repo(Base):\n    items = {}",
            "class", "class Repo(Base):", ("items = {}", "items = []"), ("Base", "Store")),
        ["python: string default"] = new(
            "def greet(name='world'):\n    print({name})",
            "function", "def greet(name='world'):", ("print({name})", "print([name])"), ("'world'", "'there'")),
        ["gdscript: static func"] = new(
            "static func add(a: int, b: int) -> int:\n\treturn {a: b}",
            "function", "static func add(a: int, b: int) -> int:", ("{a: b}", "{b: a}"), ("b: int", "b: float")),
        ["rust: lifetimes"] = new(
            "pub fn first<'a>(x: &'a str) -> &'a str {\n    x.split(' ').next().unwrap()\n}",
            "function", "pub fn first<'a>(x: &'a str) -> &'a str", ("split(' ')", "split(',')"), ("x: &'a str", "x: &'a String")),
        ["rust: static lifetime"] = new(
            "fn name(x: &'static str) {\n    println!(\"{}\", x);\n}",
            "function", "fn name(x: &'static str)", ("println!(\"{}\", x);", "println!(\"{} {}\", x, x);"), ("&'static str", "&'static [u8]")),
        ["rust: multi-line attribute"] = new(
            "#[cfg_attr(\n    feature = \"serde\",\n    derive(Serialize)\n)]\npub struct Point { x: i32 }",
            "struct", "pub struct Point", ("x: i32", "x: i64"), ("Point", "Point2")),
        ["rust: inline attribute"] = new(
            "#[inline] pub fn add(a: i32, b: i32) -> i32 {\n    a + b\n}",
            "function", "pub fn add(a: i32, b: i32) -> i32", ("a + b", "a - b"), ("b: i32", "b: i64")),
        ["cpp: member-initializer list"] = new(
            "Widget::Widget(int size) :\n    m_size(size)\n{\n    init();\n}",
            "constructor", "Widget::Widget(int size) : m_size(size)", ("init();", "init(1);"), ("int size", "long size")),
        ["cpp: char literal default"] = new(
            "void put(char c = '{', int n = 1) {\n    write(c, n);\n}",
            "function", "void put(char c = '{', int n = 1)", ("write(c, n);", "write(n, c);"), ("int n", "long n")),
        ["cpp: standard attribute"] = new(
            "[[nodiscard]] int count() const {\n    return n;\n}",
            "method", "int count() const", ("return n;", "return 0;"), ("count() const", "count()")),
        ["java: annotation on the declaration line"] = new(
            "@Override public int hashCode() {\n    return 1;\n}",
            "method", "public int hashCode()", ("return 1;", "return 2;"), ("int hashCode", "long hashCode")),
        ["java: throws on the next line"] = new(
            "@Transactional(readOnly = true)\npublic void save(@NotNull Order o)\n        throws IOException {\n    repo.save(o);\n}",
            "method", "public void save(@NotNull Order o) throws IOException", ("repo.save(o);", "repo.drop(o);"), ("IOException", "SQLException")),
        ["go: method"] = new(
            "func (s *Server) Handle(w http.ResponseWriter, r *http.Request) error {\n\treturn nil\n}",
            "method", "func (s *Server) Handle(w http.ResponseWriter, r *http.Request) error", ("return nil", "return err"), (") error {", ") bool {")),
        ["go: slice of slices"] = new(
            "func Merge(a, b []int) [][]int {\n\treturn [][]int{a, b}\n}",
            "function", "func Merge(a, b []int) [][]int", ("{a, b}", "{b, a}"), ("int) [][]int", "int) []int")),
        ["go: type parameters"] = new(
            "func Map[T, U any](xs []T, f func(T) U) []U {\n\treturn nil\n}",
            "function", "func Map[T, U any](xs []T, f func(T) U) []U", ("return nil", "return xs"), ("U any", "U comparable")),
        ["kotlin: return type on the next line"] = new(
            "override fun load(id: Long):\n    Result<User> {\n    return repo.find(id)\n}",
            "method", "override fun load(id: Long): Result<User>", ("repo.find(id)", "repo.get(id)"), ("Result<User>", "Result<Admin>")),
        ["kotlin: supertype on the next line"] = new(
            "class Repo(private val db: Db) :\n    Base(db) {\n    fun all() = db.all()\n}",
            "class", "class Repo(private val db: Db) : Base(db)", ("db.all()", "db.none()"), ("Base(db)", "Other(db)")),
        ["kotlin: annotation on the declaration line"] = new(
            "@JvmStatic fun create(): Repo {\n    return Repo()\n}",
            "function", "fun create(): Repo", ("return Repo()", "return Repo(1)"), ("(): Repo", "(): Store")),
    };

    public static IEnumerable<object[]> SampleNames() => Samples.Keys.Select(k => new object[] { k });

    private static string Hash(string text, string kind)
    {
        int lineCount = text.Split('\n').Length;
        var symbol = new OutlineSymbol("Sym", kind, 1, lineCount);
        var outline = new FileSymbolOutline("src/sample", new[] { symbol });
        return ArchSymbolUtilities.ComputeSignatureHash(outline, symbol, text);
    }

    [Theory]
    [MemberData(nameof(SampleNames))]
    public void ExtractsExactlyTheDeclarationHeader(string name)
    {
        var sample = Samples[name];
        string[] lines = sample.Text.Split('\n');
        Assert.Equal(sample.Header, ArchSymbolUtilities.ExtractDeclarationHeader(lines, 1, lines.Length));
    }

    [Theory]
    [MemberData(nameof(SampleNames))]
    public void BodyEditKeepsTheSignatureHash_SignatureEditChangesIt(string name)
    {
        var sample = Samples[name];
        string original = Hash(sample.Text, sample.Kind);

        if (sample.BodyEdit is { } body)
        {
            Assert.Contains(body.Old, sample.Text);
            Assert.Equal(original, Hash(sample.Text.Replace(body.Old, body.New), sample.Kind));
        }

        Assert.Contains(sample.SignatureEdit.Old, sample.Text);
        Assert.NotEqual(original, Hash(sample.Text.Replace(sample.SignatureEdit.Old, sample.SignatureEdit.New), sample.Kind));
    }
}
