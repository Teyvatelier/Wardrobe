using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;

namespace SkinSwitchNative;

// The importer also passes diagnostics through exceptions and string-based report collections.
// Keep their origin by object identity until they reach the file writer. An author string
// with the same spelling as a translated message is still a literal argument.
internal sealed record ReportMessage(
    [property: JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] string Key=null,
    [property: JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] string Literal=null,
    [property: JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] ReportMessage[] Args=null,
    [property: JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] decimal? Number=null) {
    static readonly ConditionalWeakTable<string,ReportMessage> origins=new();

    internal static string Remember(string text,string key,object[] values) {
        if(origins.TryGetValue(text,out var existing)){
            if(values.Length==0 && existing.Key==key)return text;
            text=new string(text.AsSpan());
        }
        origins.GetValue(text,_=>new(Key:key,Args:values.Length==0?null:values.Select(Argument).ToArray()));
        return text;
    }
    static ReportMessage Argument(object value) {
        if(value is string s)return origins.TryGetValue(s,out var message)?message:new(Literal:s);
        if(value is int or long or decimal)
            return new(Number:Convert.ToDecimal(value,CultureInfo.InvariantCulture));
        if(value is float or double){
            double n=Convert.ToDouble(value,CultureInfo.InvariantCulture);
            if(Math.Abs(n)<(double)decimal.MaxValue)return new(Number:(decimal)n);
        }
        return new(Literal:value?.ToString()??"");
    }
    internal static ReportMessage Capture(string text) =>
        text!=null && origins.TryGetValue(text,out var message)?message:LegacyReport.Read(text);

    internal string Render(IReadOnlyDictionary<string,string> language) {
        if(Key==null)return Literal??Number?.ToString(CultureInfo.CurrentCulture)??"";
        if(!language.TryGetValue(Key,out var template))template=Locale.English[Key];
        if(Args is not {Length:>0})return template;
        var values=Args.Select(arg=>arg.Number is {} n?(object)n:arg.Render(language)).ToArray();
        return string.Format(CultureInfo.CurrentCulture,template,values);
    }
    internal string Display(IReadOnlyDictionary<string,string> language,string fallback) {
        try { return Render(language); }
        catch(Exception e) when(e is KeyNotFoundException or FormatException) { return fallback; }
    }
}
