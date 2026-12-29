// Finds Windows calls that are newer than the phone. Usage: api-check <app.exe|dll> <Windows.winmd> [contract version, 3 = build 14393]
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;

int newest = args.Length > 2 ? int.Parse(args[2]) : 3;
using var winPe = new PEReader(File.OpenRead(args[1]));
var win = winPe.GetMetadataReader();

string AttributeType(MetadataReader r, CustomAttribute a)
{
    if (a.Constructor.Kind != HandleKind.MemberReference) return "";
    var parent = r.GetMemberReference((MemberReferenceHandle)a.Constructor).Parent;
    return parent.Kind == HandleKind.TypeReference ? r.GetString(r.GetTypeReference((TypeReferenceHandle)parent).Name) : "";
}
// (UniversalApiContract major version, or 0 if it belongs to another contract; ExclusiveTo class)
(int version, string owner, string contract) Facts(TypeDefinition type)
{
    int version = 0; string owner = "", contract = "";
    foreach (var h in type.GetCustomAttributes())
    {
        var a = win.GetCustomAttribute(h);
        string name = AttributeType(win, a);
        var blob = win.GetBlobReader(a.Value);
        blob.ReadUInt16();
        if (name == "ContractVersionAttribute")
        {
            if (blob.RemainingBytes > 8) { contract = blob.ReadSerializedString() ?? ""; }
            version = (int)(blob.ReadUInt32() >> 16);
        }
        else if (name == "ExclusiveToAttribute") owner = (blob.ReadSerializedString() ?? "").Split(',')[0];
    }
    return (version, owner, contract);
}

var types = new Dictionary<string, (int version, string contract)>();
var members = new Dictionary<string, int>();        // "Class.Member/parameters" -> oldest version that has it
foreach (var h in win.TypeDefinitions)
{
    var t = win.GetTypeDefinition(h);
    string name = win.GetString(t.Namespace) + "." + win.GetString(t.Name);
    var f = Facts(t);
    types[name] = (f.version, f.contract);
    if (f.owner.Length == 0) continue;
    foreach (var mh in t.GetMethods())
    {
        var m = win.GetMethodDefinition(mh);
        var sig = win.GetBlobReader(m.Signature);
        sig.ReadSignatureHeader();
        string key = f.owner + "." + win.GetString(m.Name).Replace("put_", "set_") + "/" + sig.ReadCompressedInteger();
        members[key] = members.TryGetValue(key, out int old) ? Math.Min(old, f.version) : f.version;
    }
}

using var appPe = new PEReader(File.OpenRead(args[0]));
var app = appPe.GetMetadataReader();
string RefName(TypeReferenceHandle h) { var t = app.GetTypeReference(h); return app.GetString(t.Namespace) + "." + app.GetString(t.Name); }
int checkedCount = 0;
var problems = new SortedSet<string>();
foreach (var h in app.TypeReferences)
{
    string name = RefName(h);
    if (!types.TryGetValue(name, out var t)) continue;
    checkedCount++;
    if (t.contract.Length > 0 && !t.contract.Contains("UniversalApiContract") && !t.contract.Contains("FoundationContract")) problems.Add($"other contract: {name} ({t.contract})");
    else if (t.version > newest) problems.Add($"TOO NEW: {name} needs version {t.version}");
}
foreach (var h in app.MemberReferences)
{
    var m = app.GetMemberReference(h);
    if (m.Parent.Kind != HandleKind.TypeReference) continue;
    string type = RefName((TypeReferenceHandle)m.Parent);
    if (!types.ContainsKey(type) || m.GetKind() != MemberReferenceKind.Method) continue;
    checkedCount++;
    var sig = app.GetBlobReader(m.Signature);
    sig.ReadSignatureHeader();
    string key = type + "." + app.GetString(m.Name).Replace("put_", "set_") + "/" + sig.ReadCompressedInteger();
    if (members.TryGetValue(key, out int version) && version > newest) problems.Add($"TOO NEW: {key} needs version {version}");
}
foreach (var p in problems) Console.WriteLine(p);
Console.WriteLine($"{checkedCount} Windows types and calls checked against contract version {newest}");
