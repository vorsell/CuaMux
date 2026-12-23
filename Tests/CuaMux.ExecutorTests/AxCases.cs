using System.Text.Json;
using System.Text.Json.Nodes;
using CuaMux.Contracts;
using CuaMux.Driver;
using CuaMux.Manager;

namespace CuaMux.ExecutorTests;

internal static partial class Suite
{
    private static void AxCases(Action<string,Action> test,WindowInfo win)
    {
        var button=new AxNode("run","Button","Run",Enabled:true,Actionable:true,
            Window:new(10,20,70,25),AutomationId:"RunButton",Actions:["invoke"]);
        var check=button with {Id="check",Role="CheckBox",Name="Option",AutomationId="Toggle",
            Actions=["invoke","toggle"],States=["selected"],Window=new(10,60,70,25)};
        static JsonElement Diff(AxNode[] before,AxNode[] after,ClientCommand? query=null,bool? complete=true)=>
            Wire.Value(Trees.Diff(new("t1",before,complete),new("t2",after,true),query??new(CommandKind.Diff)));

        test("AX metadata round-trips without tokens, protected fields or fabricated capabilities",()=>
        {
            var raw=JsonNode.Parse("""
                {"elements":[
                  {"element_index":0,"role":"Button","element_token":"native-only","automation_id":"Save","actions":["invoke"]},
                  {"element_index":1,"role":"Button","element_token":"ignored","automation_id":"Off","enabled":false,"actions":["invoke"]},
                  {"role":"Edit","automation_id":"password-id","is_password":true,"actions":["secret"],"value":"secret"},
                  {"role":"Edit","actions":["text","set_value","text"]},
                  {"role":"Edit","actions":["text",null]},
                  {"role":"Button","actions":[]}
                ],"observations":[{"parent_index":0,"role":"Text","automation_id":"status"}]}
                """)!.AsObject();
            raw["elements"]![4]!["automation_id"]=new string('x',513);
            var read=TreeReader.Read(raw,win);
            var tree=DesktopPayload.Decode<AxTree>(DesktopPayload.Encode(read.Tree));
            var nodes=tree.Nodes;
            Check(nodes[0] is {AutomationId:"Save",Actions:["invoke"],Actionable:true});
            Check(nodes[1] is {Actions:["invoke"],Actionable:false,Enabled:false});
            Check(nodes[2] is {Protected:true,AutomationId:null,Actions:null});
            Check(nodes[3] is {Actions:["set_value","text"],States:null,Actionable:false});
            Check(nodes[4] is {Actions:null,AutomationId:null} && nodes[5].Actions is []);
            Check(nodes[6].AutomationId=="status" && nodes[6].Parent==nodes[0].Id && !nodes[6].Actionable);
            var text=Wire.Value(tree).GetRawText();
            Check(!text.Contains("native-only") && !text.Contains("secret") && !text.Contains("password-id"));
        });

        test("AX ID, action intersection and field regex filters preserve the default text search",()=>
        {
            var tree=new AxTree("sample",[button,check,check with {Id="protected",Protected=true}]);
            int Hits(ClientCommand q)
            {
                q.Validate();
                return Wire.Value(Trees.View(tree,true,q)).GetProperty("matches").GetInt32();
            }
            var query=new ClientCommand(CommandKind.Find,Actions:["Toggle","invoke"],AutomationId:"toggle");
            Check(Hits(query)==1 && Hits(query with {CaseSensitive=true})==0);
            Check(Hits(query with {Actions=["invoke","text"]})==0 && Hits(query with {ExactName="Option"})==1);
            var regex=new ClientCommand(CommandKind.Find,Search:"^runb.*n$",Regex:true);
            Check(Hits(regex)==0 && Hits(regex with {Field="automationId"})==1);
            Check(Hits(regex with {Field="actions",Search="^t.ggle$"})==1);
            Check(Hits(new(CommandKind.Find,Actions:["invoke"]))==2);
            Check(Hits(new(CommandKind.Find,Field:"name",Search:"run"))==1);
            Check(Hits(new(CommandKind.Find,Field:"value",Search:"run"))==0);
        });

        test("renames and checked state changes stay paired across reindexing",()=>
        {
            var after=button with {Id="check",Name="Pause"};
            var off=check with {Id="run",States=null,Actions=["toggle","invoke"]};
            var diff=Diff([button,check],[off,after]);
            Check(diff.GetProperty("total").GetInt32()==2 && diff.GetProperty("counts").GetProperty("changed").GetInt32()==2);
            var changes=diff.GetProperty("changes");
            var name=changes[0].GetProperty("fields").GetProperty("name");
            Check(name.GetProperty("before").GetString()=="Run" && name.GetProperty("after").GetString()=="Pause");
            Check(changes[0].GetProperty("matchedBy").GetString()=="automationId" &&
                changes[0].GetProperty("after").GetString()=="check");
            var state=changes[1].GetProperty("fields");
            Check(state.GetProperty("states").GetProperty("after").GetArrayLength()==0 && !state.TryGetProperty("actions",out _));
        });

        test("parent rename does not cascade or pair identical IDs in different branches",()=>
        {
            var group=button with {Id="p",Role="Group",Name="Old",AutomationId="P"};
            var sibling=group with {Id="q",AutomationId="Q"};
            var x=button with {Id="left",Parent="p"};
            var y=button with {Id="right",Parent="q"};
            var diff=Diff([group,sibling,x,y],[sibling,group with {Id="new",Name="New"},y,
                x with {Id="child",Parent="new",Actions=["expand"]}],new(CommandKind.Diff,Paths:true));
            Check(diff.GetProperty("total").GetInt32()==2);
            var child=diff.GetProperty("changes")[1];
            Check(child.GetProperty("before").GetString()=="left" && child.GetProperty("after").GetString()=="child");
            Check(child.GetProperty("fields").GetProperty("actions").GetProperty("after")[0].GetString()=="expand");
            Check(child.GetProperty("path").GetString()!.Contains("New"));
        });

        test("insertion and reordering keep distinct repeated labels and report movement only",()=>
        {
            var second=button with {Id="two",AutomationId="run2",Window=new(10,50,70,25)};
            var added=button with {Id="new",AutomationId="run3"};
            var changes=Diff([button,second],[added,second,button with {Id="moved",Window=new(10,80,70,25)}]);
            Check(changes.GetProperty("counts").GetProperty("added").GetInt32()==1);
            var delta=changes.GetProperty("changes");
            Check(delta.GetArrayLength()==2 && delta[0].GetProperty("geometryOnly").GetBoolean() &&
                delta[0].GetProperty("fields").GetProperty("window").GetProperty("after").GetProperty("y").GetInt32()==80);
            Check(delta[1].GetProperty("after").GetString()=="new");
        });

        test("conflicting IDs and indistinguishable sibling groups cannot invent a pair",()=>
        {
            var other=button with {Id="second"};
            var diff=Diff([button,other],[other,button with {Enabled=false}]);
            var entry=diff.GetProperty("changes")[0];
            Check(entry.GetProperty("kind").GetString()=="ambiguous" && !entry.TryGetProperty("after",out _)
                && !entry.TryGetProperty("fields",out _));
            var replaced=Diff([button],[button with {AutomationId="different"}]).GetProperty("counts");
            Check(replaced.GetProperty("added").GetInt32()==1 && replaced.GetProperty("removed").GetInt32()==1);
            var incomplete=Diff([button],[],complete:null).GetProperty("changes")[0];
            Check(incomplete.GetProperty("kind").GetString()=="ambiguous" &&
                incomplete.GetProperty("candidate").GetString()=="removed");
        });

        test("same rectangle alone is insufficient for a rename and neighbor inference cannot chain",()=>
        {
            var a=button with {AutomationId=null};
            var b=a with {Id="b",Name="Pause"};
            var c=a with {Id="c",Name="Close",Window=new(10,100,70,25)};
            Check(Diff([a],[b]).GetProperty("counts").GetProperty("changed").GetInt32()==0);
            var diff=Diff([check,a,c],[check,b,c with {Name="Exit"}]);
            Check(diff.GetProperty("counts").GetProperty("changed").GetInt32()==1 &&
                diff.GetProperty("changes")[0].GetProperty("matchedBy").GetString()=="neighbor");
            Check(Diff([a,check],[b with {UpstreamTruncated=true},check]).GetProperty("total").GetInt32()==2);
        });

        test("change previews are bounded, paging stable and summaries do not leak text",()=>
        {
            var after=button with {Name=new string('v',255)+"🚀"+new string('v',2000),Value="value"};
            var q=new ClientCommand(CommandKind.Diff,Paths:true,Count:1);
            var first=Diff([button,check],[after],q);
            var fields=first.GetProperty("changes")[0].GetProperty("fields");
            Check(fields.GetProperty("name").GetProperty("clipped").GetBoolean() &&
                fields.GetProperty("name").GetProperty("after").GetString()!.Length==255 &&
                fields.GetProperty("value").GetProperty("before").ValueKind==JsonValueKind.Null);
            var page=Diff([button,check],[after],q with {Offset=first.GetProperty("nextOffset").GetInt32()});
            Check(page.GetProperty("changes")[0].GetProperty("before").GetString()=="check" &&
                !page.TryGetProperty("nextOffset",out _));
            var summary=Diff([button,check],[after],q with {Summary=true});
            Check(summary.GetProperty("total").GetInt32()==2 && summary.GetProperty("changes").GetArrayLength()==0);
            var secret=button with {Name="hidden",Value="hidden",Protected=true};
            Check(!Diff([secret],[secret with {Enabled=false}],q).GetRawText().Contains("hidden"));
        });
    }
}
