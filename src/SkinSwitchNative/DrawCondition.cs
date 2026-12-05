using System.Text.RegularExpressions;

namespace SkinSwitchNative;

// Parentheses group comparisons. Outside a group, && binds more tightly than ||.
internal sealed class DrawCondition {
    readonly string term;
    readonly string op;
    readonly List<DrawCondition> children;
    DrawCondition(string term){this.term=term;}
    DrawCondition(string op,List<DrawCondition> children){this.op=op;this.children=children;}

    internal static DrawCondition Parse(string text){
        var tokens=Regex.Split(text,@"(&&|\|\||[()])").Select(t=>t.Trim()).Where(t=>t.Length!=0).ToArray();
        int at=0;
        InvalidDataException Invalid()=>new(Locale.Text("drawCondition.InvalidIniCondition", text));
        DrawCondition Group(string op,Func<DrawCondition> next){
            var first=next();
            if(at==tokens.Length || tokens[at]!=op)return first;
            var items=new List<DrawCondition>{first};
            while(at<tokens.Length && tokens[at]==op){at++;items.Add(next());}
            return new(op,items);
        }
        DrawCondition Expr(int depth)=>Group("||",()=>Group("&&",()=>Atom(depth)));
        DrawCondition Atom(int depth){
            if(at>=tokens.Length || tokens[at] is ")" or "&&" or "||")throw Invalid();
            string token=tokens[at++];
            if(token!="(")return new(token);
            if(depth>=64)throw Invalid();
            var group=Expr(depth+1);
            if(at>=tokens.Length || tokens[at++]!=")")throw Invalid();
            return group;
        }
        var result=Expr(0);
        if(at!=tokens.Length)throw Invalid();
        return result;
    }

    internal IEnumerable<string> Terms()=>term!=null?[term]:children.SelectMany(c=>c.Terms());

    internal bool Evaluate(Func<string,bool> test){
        if(term!=null)return test(term);
        // Validate every comparison even when another operand determines the result.
        bool result=op=="&&";
        foreach(var child in children){
            if(op=="&&")result&=child.Evaluate(test);
            else result|=child.Evaluate(test);
        }
        return result;
    }

    // Candidate combinations for optional texture discovery. Actual selection always
    // evaluates the expression tree directly, even when the combinations are numerous.
    internal IEnumerable<string[]> Clauses(){
        const int limit=64;
        if(term!=null)return [new[]{term}];
        if(op=="||")return children.SelectMany(c=>c.Clauses());
        if(children.All(c=>c.term!=null))return [children.Select(c=>c.term).ToArray()];
        IEnumerable<string[]> combinations=[Array.Empty<string>()];
        foreach(var child in children){
            var options=child.Clauses().Take(limit).ToArray();
            combinations=combinations.SelectMany(prefix=>options.Select(row=>prefix.Concat(row).ToArray())).Take(limit).ToArray();
        }
        return combinations;
    }
}
