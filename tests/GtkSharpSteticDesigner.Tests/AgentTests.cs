using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Threading;
using NUnit.Framework;
using GtkSharpSteticDesigner.App;
using GtkSharpSteticDesigner.Core;
using GtkSharpSteticDesigner.Mcp;

namespace GtkSharpSteticDesigner.Tests
{
	/// <summary>The protocol without a window.</summary>
	public class McpServerTests
	{
		private readonly JavaScriptSerializer json = new JavaScriptSerializer();
		private readonly List<string> calls = new List<string>();
		private ToolResult next = new ToolResult { Text = "a\nb" };
		private McpServer server;

		[SetUp]
		public void SetUp()
		{
			calls.Clear();
			next = new ToolResult { Text = "a\nb" };
			server = new McpServer((agent, tool, arguments) => {
				calls.Add(agent + " " + tool + " " + json.Serialize(arguments));
				return next;
			});
		}

		private string Raw(string message) => server.Handle(message.Replace('\'', '"'));
		private IDictionary<string, object> Ask(string message)
		{
			string answer = Raw(message);
			Assert.That(answer, Does.Not.Contain("\n"));
			return (IDictionary<string, object>)json.DeserializeObject(answer);
		}
		private static object At(object value, string path) => path.Split('/').Aggregate(value, (v, p) => v is IDictionary<string, object> map ? map.TryGetValue(p, out var found) ? found : null : ((IList)v)[int.Parse(p)]);
		private const string Meta = "'_meta':{'io.modelcontextprotocol/protocolVersion':'2026-07-28','io.modelcontextprotocol/clientCapabilities':{},'io.modelcontextprotocol/clientInfo':{'name':'new-client','version':'1'}}";

		[Test]
		public void OlderClientBeginsWithInitialize()
		{
			var answer = Ask("{'jsonrpc':'2.0','id':1,'method':'initialize','params':{'protocolVersion':'2025-06-18','capabilities':{},'clientInfo':{'name':'old-client','version':'1'}}}");
			Assert.That(At(answer, "id"), Is.EqualTo(1));
			Assert.That(At(answer, "result/protocolVersion"), Is.EqualTo("2025-06-18"));
			Assert.That(At(answer, "result/capabilities/tools"), Is.Not.Null);
			Assert.That(At(answer, "result/serverInfo/name"), Is.EqualTo("gtksharp-stetic-designer"));
			Assert.That(At(answer, "result/serverInfo/version"), Is.EqualTo("0.1-beta"));
			Assert.That(At(Ask("{'jsonrpc':'2.0','id':'x','method':'initialize','params':{'protocolVersion':'1999-01-01'}}"), "result/protocolVersion"), Is.EqualTo("2025-11-25"));
			Assert.That(Raw("{'jsonrpc':'2.0','method':'notifications/initialized'}"), Is.Null);
			Assert.That(Raw("{'jsonrpc':'2.0','id':2,'method':'ping'}"), Is.EqualTo("{\"jsonrpc\":\"2.0\",\"id\":2,\"result\":{}}"));
			Assert.That(At(Ask("{'jsonrpc':'2.0','id':3,'method':'tools/list'}"), "result/ttlMs"), Is.Null);
			var called = Ask("{'jsonrpc':'2.0','id':4,'method':'tools/call','params':{'name':'get_structure','arguments':{'view':'A'}}}");
			Assert.That(At(called, "result/content/0/text"), Is.EqualTo("a\nb"));
			Assert.That(At(called, "result/isError"), Is.False);
			Assert.That(At(called, "result/resultType"), Is.Null);
			Assert.That(calls, Is.EqualTo(new[] { "old-client get_structure {\"view\":\"A\"}" }));
		}

		[Test]
		public void NewerClientNamesTheVersionInEachRequest()
		{
			var found = Ask("{'jsonrpc':'2.0','id':1,'method':'server/discover','params':{" + Meta + "}}");
			Assert.That(At(found, "result/supportedVersions"), Is.EqualTo(new[] { "2026-07-28" }));
			Assert.That(At(found, "result/resultType"), Is.EqualTo("complete"));
			Assert.That(((IDictionary<string, object>)At(found, "result/_meta")).Keys, Is.EqualTo(new[] { "io.modelcontextprotocol/serverInfo" }));
			var list = Ask("{'jsonrpc':'2.0','id':2,'method':'tools/list','params':{" + Meta + "}}");
			Assert.That(At(list, "result/ttlMs"), Is.EqualTo(3600000));
			Assert.That(At(list, "result/cacheScope"), Is.EqualTo("public"));
			next = new ToolResult { Text = "", Png = "AAAA" };
			var picture = Ask("{'jsonrpc':'2.0','id':3,'method':'tools/call','params':{'name':'get_picture','arguments':{'view':'A'}," + Meta + "}}");
			Assert.That(json.Serialize(At(picture, "result/content")), Is.EqualTo("[{\"type\":\"image\",\"data\":\"AAAA\",\"mimeType\":\"image/png\"}]"));
			Assert.That(calls.Single(), Does.StartWith("new-client get_picture"));
			var wrong = Ask("{'jsonrpc':'2.0','id':4,'method':'tools/list','params':{" + Meta.Replace("2026-07-28", "2030-01-01") + "}}");
			Assert.That(At(wrong, "error/code"), Is.EqualTo(-32022));
			Assert.That(At(wrong, "error/data/supported"), Is.EqualTo(new[] { "2026-07-28" }));
			Assert.That(At(Ask("{'jsonrpc':'2.0','id':5,'method':'server/discover'}"), "error/code"), Is.EqualTo(-32602));
		}

		[TestCase("{", -32700)]
		[TestCase("[]", -32600)]
		[TestCase("{'jsonrpc':'2.0','id':1}", -32600)]
		[TestCase("{'jsonrpc':'2.0','id':1,'method':'resources/list'}", -32601)]
		[TestCase("{'jsonrpc':'2.0','id':1,'method':'tools/call','params':{'name':'format_disk'}}", -32602)]
		public void WrongMessagesAreAnsweredWithACode(string message, int code) => Assert.That(At(Ask(message), "error/code"), Is.EqualTo(code));

		[Test]
		public void MistypedArgumentIsAnErrorOfTheTool()
		{
			var answer = Ask("{'jsonrpc':'2.0','id':1,'method':'tools/call','params':{'name':'get_structure','arguments':{'veiw':'A'}}}");
			Assert.That(At(answer, "result/isError"), Is.True);
			Assert.That(At(answer, "result/content/0/text"), Does.Contain("veiw"));
			Assert.That(calls, Is.Empty);
		}

		[Test]
		public void ToolsAreDescribed()
		{
			foreach(var tool in ToolList.All) {
				Assert.That(tool.Description, Is.Not.Empty);
				Assert.That(tool.Required, Is.SubsetOf(tool.Arguments));
			}
			Assert.That(ToolList.All.Where(t => !t.IsReading).Select(t => t.Name), Is.EqualTo(new[] { "show_view", "edit_view", "create_view", "undo_task", "redo_task", "edit_icons", "update_code", "rename_view", "delete_view", "save" }));
		}
	}

	/// <summary>Calls of an agent on the small solution.</summary>
	public partial class SolutionTests
	{
		private static Dictionary<string, object> Args(params object[] pairs) => Enumerable.Range(0, pairs.Length / 2).ToDictionary(i => (string)pairs[i * 2], i => pairs[i * 2 + 1]);
		private static Dictionary<string, object> Op(string op, params object[] pairs) => Args(new object[] { "op", op }.Concat(pairs).ToArray());

		private async Task<string> Ask(string tool, params object[] arguments)
		{
			var answer = await new AgentTools(model).CallAsync(tool, Args(arguments));
			Assert.That(answer.IsError, Is.False, answer.Text);
			return answer.Text.Replace("\r", "");
		}

		private async Task<string> AskError(string tool, params object[] arguments)
		{
			var answer = await new AgentTools(model).CallAsync(tool, Args(arguments));
			Assert.That(answer.IsError, answer.Text);
			return answer.Text.Replace("\r", "");
		}

		private Task<string> EditByAgent(string view, string task, params Dictionary<string, object>[] operations) => Ask("edit_view", "view", view, "task", task, "operations", operations);

		[Test]
		public async Task AgentReadsViews()
		{
			Assert.That(await Ask("get_status"), Does.Contain("nothing"));
			Assert.That(await AskError("get_structure", "view", "App.Other"), Does.Contain("Ask the user to open"));
			await model.OpenAsync(Solution);
			await model.ShowAsync("App.First");
			Assert.That(await Ask("get_status"), Does.Contain(Solution).And.Contain("looks at: App.First").And.Contain("Unsaved views: none").And.Contain("not allowed"));
			Assert.That(await Ask("list_views", "search", "app o"), Is.EqualTo("App.Other (App)").Or.StartsWith("App.Other (App) code"));
			Assert.That((await Ask("list_views")).Split('\n').Length, Is.EqualTo(5));
			Assert.That(await Ask("get_structure", "view", "Other"), Is.EqualTo("App.Other: Gtk.Bin\n  label1: Gtk.Label \"Other\"\n"));
			Assert.That(await AskError("get_structure", "view", "Missing"), Does.Contain("no view Missing"));
			Assert.That(await Ask("get_properties", "view", "App.Other", "element", "label1"), Does.Contain("Name = \"label1\"").And.Contain("LabelProp = \"Other\"").And.Contain("Visible = \"True\" (not set) [True, False]"));
			Assert.That(await AskError("get_properties", "view", "App.Other", "element", "label9"), Does.Contain("no element label9"));
			Assert.That(await Ask("get_markup", "view", "App.Other", "element", "label1"), Does.StartWith("<widget class=\"Gtk.Label\" id=\"label1\""));
			Assert.That(await Ask("get_markup", "view", "App.Other", "changes", true), Is.EqualTo("The markup has no unsaved changes"));
			Assert.That(await Ask("get_code", "view", "App.Other"), Does.Contain("this.label1 = new global::Gtk.Label"));
			Assert.That(await Ask("list_controls", "view", "App.Other", "search", "Gtk.E"), Does.Contain("Gtk.Entry").And.Not.Contain("Gtk.Label"));
			Assert.That(await Ask("list_controls", "view", "Lib.Second"), Does.Contain("Lib.Panel"));
			var picture = await new AgentTools(model).CallAsync("get_picture", Args("view", "App.Other", "element", "label1"));
			Assert.That(picture.Png, Is.Not.Null, picture.Text);
			Assert.That(picture.Png.Take(4), Is.EqualTo(new byte[] { 0x89, 0x50, 0x4E, 0x47 }));
			Assert.That(picture.Text, Does.Contain("label1 is at"));
			Assert.That(model.CurrentView, Is.EqualTo("App.First"), "reading does not switch the view of the user");
			Assert.That(model.IsModified, Is.False);
		}

		[Test]
		public async Task AgentEditsInTheBackgroundAndATaskIsOneUndo()
		{
			await model.OpenAsync(Solution);
			await model.ShowAsync("App.First");
			string before = File.ReadAllText(AppStetic);
			string answer = await EditByAgent("App.Other", "Name field", Op("delete", "element", "label1"), Op("add", "type", "Gtk.VBox", "target", "App.Other", "new_name", "vboxMain"),
				Op("add", "type", "Gtk.Entry", "target", "vboxMain", "new_name", "entryName"), Op("set", "element", "entryName", "name", "IsEditable", "value", false), Op("set_handler", "element", "entryName", "name", "Changed", "value", "OnNameChanged"));
			Assert.That(answer, Does.Contain("2. add: vboxMain").And.Contain("3. add: entryName").And.Contain("not saved"));
			await EditByAgent("App.Other", "Name field", Op("add", "type", "Gtk.Toolbar", "target", "entryName", "place", "before"), Op("add_toolbar_button", "target", "toolbar1", "new_name", "actionFind"), Op("set", "element", "toolbar1#0", "name", "Label", "value", "Find"));
			Assert.That(await Ask("get_structure", "view", "App.Other"), Does.Contain("toolbar1#0: Gtk.Action actionFind \"Find\"").And.Contain("entryName: Gtk.Entry"));
			Assert.That(await Ask("get_markup", "view", "App.Other", "changes", true), Does.Contain("+").And.Contain("OnNameChanged"));
			Assert.That(model.CurrentView, Is.EqualTo("App.First"));
			Assert.That(model.AgentViews.Select(v => v.Id), Is.EqualTo(new[] { "App.Other" }));
			Assert.That(model.ModifiedViews, Is.EqualTo(new[] { "App.Other" }));
			Assert.That(File.ReadAllText(AppStetic), Is.EqualTo(before));

			await model.ShowAsync("App.Other");
			await model.UndoAsync();
			Assert.That(model.IsModified || model.CanUndo, Is.False, "both calls are undone at once");
			Assert.That(model.AgentViews, Is.Empty);
			await model.RedoAsync();
			Assert.That(model.MarkupText, Does.Contain("actionFind"));
		}

		[Test]
		public async Task AgentDoesNotMixItsEditsWithThoseOfTheUser()
		{
			await model.OpenAsync(Solution);
			await model.ShowAsync("App.Other");
			await model.SelectAsync("label1");
			await EditByAgent("App.Other", "Text", Op("set", "element", "label1", "name", "LabelProp", "value", "Agent 1"));
			Assert.That(model.Selected.Id, Is.EqualTo("label1"));
			Assert.That(model.Details.Single(d => d.Name == "LabelProp").Value, Is.EqualTo("Agent 1"), "the user sees the edit at once");
			await model.EditAsync(e => { e.SetProperty("label1", "Tooltip", "User"); return null; });
			Assert.That(await AskError("undo_task", "view", "App.Other"), Does.Contain("not made by an agent"));
			await EditByAgent("App.Other", "Text", Op("set", "element", "label1", "name", "LabelProp", "value", "Agent 2"));
			await Ask("undo_task", "view", "App.Other");
			Assert.That(model.MarkupText, Does.Contain("Agent 1").And.Contain("User"));
			await model.UndoAsync();
			Assert.That(model.MarkupText, Does.Contain("Agent 1").And.Not.Contain("User"));
			await model.UndoAsync();
			Assert.That(model.IsModified, Is.False);
		}

		[Test]
		public async Task WrongEditOfAnAgentChangesNothing()
		{
			await model.OpenAsync(Solution);
			await model.ShowAsync("App.Other");
			await EditByAgent("App.Other", "First", Op("set", "element", "label1", "name", "LabelProp", "value", "One"));
			await model.UndoAsync();
			var fine = Op("set", "element", "label1", "name", "LabelProp", "value", "Two");
			async Task Refused(Dictionary<string, object> operation, string reason) =>
				Assert.That(await AskError("edit_view", "view", "App.Other", "task", "Second", "operations", new object[] { fine, operation }), Does.Contain("Nothing is changed. Operation 2").And.Contain(reason));
			await Refused(Op("set", "element", "label9", "name", "LabelProp", "value", "x"), "label9");
			await Refused(Op("set", "element", "label1", "name", "LabelProp"), "value is missing");
			await Refused(Op("delete", "element", "label1", "traget", "x"), "traget");
			await Refused(Op("explode"), "unknown operation");
			await Refused(Op("set", "element", "label1", "name", "NoSuchProperty", "value", "x"), "NoSuchProperty");
			await Refused(Op("reset", "element", "label1", "name", "NoSuchProperty"), "NoSuchProperty");
			await Refused(Op("set", "element", "label1", "name", "Sensitive", "value", "yes"), "True or False");
			await Refused(Op("set", "element", "label1", "name", "WidthRequest", "value", "wide"), "a number");
			await Refused(Op("set", "element", "label1", "name", "Justify", "value", "Middle"), "Center");
			await Refused(Op("set_packing", "element", "label1", "name", "Expand", "value", "True"), "packing property Expand");
			await Refused(Op("set_handler", "element", "label1", "name", "Clicked", "value", "OnClick"), "event Clicked");
			await Refused(Op("add", "type", "Gtk.NoSuchControl", "target", "App.Other"), "NoSuchControl");
			Assert.That(model.IsModified, Is.False);
			Assert.That(model.CanRedo, "the history of the user is as it was");
			Assert.That(model.Error, Is.Empty, "the errors of the agent do not appear in the window");
			Assert.That(model.Root.Markup, Is.SameAs(model.Root.All().First(n => n.Id == "label1").Markup.ParentNode.ParentNode));
			await model.RedoAsync();
			Assert.That(model.MarkupText, Does.Contain("One"));

			var asked = await new AgentTools(model) { IsUserAsked = () => true }.CallAsync("edit_view", Args("view", "App.Other", "task", "t", "operations", new object[] { fine }));
			Assert.That(asked.IsError && asked.Text.Contains("waiting for the user"));
		}

		[Test]
		public async Task AgentSavesOnlyWithPermissionAndOnlyItsEdits()
		{
			await model.OpenAsync(Solution);
			await EditByAgent("App.Other", "Text", Op("set", "element", "label1", "name", "LabelProp", "value", "By agent"));
			Assert.That(await AskError("save"), Does.Contain("not allowed"));
			model.AgentMaySave = true;
			await model.ShowAsync("App.Third");
			await model.EditAsync(e => { e.SetProperty("label1", "LabelProp", "By user"); return null; });
			Assert.That(await AskError("save"), Does.Contain("App.Third").And.Not.Contain("App.Other"));
			Assert.That(File.ReadAllText(AppStetic), Does.Not.Contain("By "));
			await model.UndoAsync();
			Assert.That(await Ask("save"), Is.EqualTo("Saved: App.Other"));
			Assert.That(File.ReadAllText(AppStetic), Does.Contain("By agent"));
			Assert.That(File.ReadAllText(Path.Combine(Path.GetDirectoryName(AppStetic), "App.Other.cs")), Does.Contain("By agent"));
			Assert.That(model.AgentViews, Is.Empty);
			Assert.That(await AskError("save"), Does.Contain("nothing to save"));
		}

		[Test]
		public async Task AgentCreatesViewsOnlyWithPermission()
		{
			var wanted = new object[] { "project", "app", "kind", "dialog", "name", "AskName", "folder", @"Dialogs\Small" };
			Assert.That(await AskError("create_view", wanted), Does.Contain("Nothing is open"));
			await model.OpenAsync(Solution);
			await model.ShowAsync("App.First");
			string folder = Path.GetDirectoryName(AppProject), before = File.ReadAllText(AppStetic);
			Assert.That(await AskError("create_view", wanted), Does.Contain("not allowed").And.Contain(DesignerModel.PermissionText));
			model.AgentMaySave = true;
			Assert.That(await AskError("create_view", "kind", "dialog", "name", "AskName"), Does.Contain("Projects: "));
			Assert.That(await AskError("create_view", "project", "None", "kind", "dialog", "name", "AskName"), Does.Contain("no project None"));
			Assert.That(await AskError("create_view", "project", "App", "kind", "frame", "name", "AskName"), Does.Contain("widget, dialog or window"));
			Assert.That(await AskError("create_view", "project", "App", "kind", "dialog", "name", "2x"), Does.Contain("2x"));
			Assert.That(await AskError("create_view", "project", "App", "kind", "dialog", "name", "AskName", "folder", @"..\Lib", "namespace", "App"), Does.Contain("inside the project"));
			Assert.That(await AskError("create_view", "project", "App", "kind", "widget", "name", "First", "namespace", "App"), Does.Contain("already has App.First"));
			Assert.That(File.ReadAllText(AppStetic), Is.EqualTo(before));

			await EditByAgent("App.Other", "Text", Op("set", "element", "label1", "name", "LabelProp", "value", "Unsaved"));
			Assert.That(await Ask("create_view", wanted), Does.StartWith("Created App.Dialogs.Small.AskName in App"));
			Assert.That(File.ReadAllText(Path.Combine(folder, @"Dialogs\Small\AskName.cs")), Does.Contain("partial class AskName : Gtk.Dialog"));
			Assert.That(File.ReadAllText(AppStetic), Does.Contain("App.Dialogs.Small.AskName").And.Not.Contain("Unsaved"));
			Assert.That(model.CurrentView, Is.EqualTo("App.First"));
			Assert.That(model.ModifiedViews, Is.EqualTo(new[] { "App.Other" }));
			Assert.That(await AskError("create_view", wanted), Does.Contain("already has"));

			// The usual course: fill the new view and save
			await EditByAgent("App.Dialogs.Small.AskName", "Field", Op("add", "type", "Gtk.Entry", "target", await FirstSlot("App.Dialogs.Small.AskName"), "new_name", "entryName"));
			await Ask("save");
			Assert.That(model.IsModified, Is.False);
			Assert.That(File.ReadAllText(Path.Combine(folder, @"gtk-gui\App.Dialogs.Small.AskName.cs")), Does.Contain("entryName"));
		}

		private async Task<string> FirstSlot(string view)
		{
			string structure = await Ask("get_structure", "view", view);
			return structure.Split('\n').Select(l => l.Trim().Split(':', ' ')[0]).First(id => id.Contains("/"));
		}

		/// <summary>The user can press Ctrl+S at any moment.</summary>
		[Test]
		public async Task SavingAndCreatingDoNotLoseEachOther()
		{
			await model.OpenAsync(Solution);
			model.AgentMaySave = true;
			await model.ShowAsync("App.Third");
			for(int i = 0; i < 5; i++) {
				string text = "Text " + i;
				await model.EditAsync(e => { e.SetProperty("label1", "LabelProp", text); return null; });
				var creating = Ask("create_view", "project", "App", "kind", "widget", "name", "New" + i);
				var saving = model.SaveAsync();
				await creating;
				Assert.That(await saving, model.Error);
				Assert.That(File.ReadAllText(AppStetic), Does.Contain(text).And.Contain("App.New" + i));
				Assert.That(model.IsModified, Is.False);
			}
		}

		[Test]
		public async Task AgentWaitsForConsentToReplaceDifferentCode()
		{
			string file = Path.Combine(Path.GetDirectoryName(AppStetic), "App.Other.cs");
			await model.OpenAsync(Solution);
			model.ConfirmReplacing = update => throw new InvalidOperationException("an agent must not open a dialog");
			var edit = new object[] { "view", "App.Other", "task", "Text", "operations", new object[] { Op("set", "element", "label1", "name", "LabelProp", "value", "New") } };
			await Ask("get_code", "view", "App.Other");
			File.WriteAllText(file, (await Ask("get_code", "view", "App.Other")).Replace("\"Other\"", "\"By hand\""));
			Assert.That(await AskError("edit_view", edit), Does.Contain("Review").And.Contain("By hand"));
			Assert.That(model.IsModified, Is.False);
			Assert.That(model.AgentQuestion.Id, Is.EqualTo("App.Other"));
			model.AnswerAgent(false);
			Assert.That(model.AgentQuestion, Is.Null);
			await AskError("edit_view", edit);
			model.AnswerAgent(true);
			await Ask("edit_view", edit);
			Assert.That(model.ModifiedViews, Is.EqualTo(new[] { "App.Other" }));
		}

		/// <summary>The real server process, the real pipe and the real window.</summary>
		[Test, RequiresThread(ApartmentState.STA)]
		public void AgentWorksThroughTheServerWithTheWindow()
		{
			string pipe = "GtkSharpSteticDesigner-test-" + Guid.NewGuid().ToString("N");
			var json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
			string settings = Path.Combine(temp.Root, "settings.xml");
			var window = new MainWindow(Paths.Renderer, new UserSettings(settings)) { WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = 0, ShowActivated = false, ShowInTaskbar = false };
			window.Show();
			var server = Process.Start(new ProcessStartInfo(typeof(McpServer).Assembly.Location, "--pipe " + pipe) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, StandardOutputEncoding = new UTF8Encoding(false) });
			try {
				var input = new StreamWriter(server.StandardInput.BaseStream, new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
				int id = 0;
				IDictionary<string, object> Send(string method, Dictionary<string, object> parameters)
				{
					input.WriteLine(json.Serialize(Args("jsonrpc", "2.0", "id", ++id, "method", method, "params", parameters)));
					var reading = server.StandardOutput.ReadLineAsync();
					WindowPicture.Wait(reading);
					var answer = (IDictionary<string, object>)json.DeserializeObject(reading.Result);
					Assert.That(answer["id"], Is.EqualTo(id));
					return (IDictionary<string, object>)answer["result"];
				}
				IDictionary<string, object> Call(string tool, params object[] arguments) => Send("tools/call", Args("name", tool, "arguments", Args(arguments)));
				string Text(IDictionary<string, object> result) => (string)((IDictionary<string, object>)((object[])result["content"])[0])["text"];

				var opened = (DesignerModel)window.DataContext;
				WindowPicture.Wait(window.OpenAsync(Solution));
				WindowPicture.Wait(opened.ShowAsync("App.Other"));
				Send("initialize", Args("protocolVersion", "2025-11-25", "clientInfo", Args("name", "test-agent")));
				Assert.That(((object[])Send("tools/list", null)["tools"]).Length, Is.EqualTo(ToolList.All.Count));
				Assert.That(Text(Call("get_status")), Does.Contain("No connection"), "the window does not listen yet");

				window.AcceptAgents(pipe);
				Assert.That(window.AgentBar.IsVisible, Is.False);
				Assert.That(Text(Call("list_windows")), Does.Contain(pipe).And.Contain(Solution));
				Assert.That(window.AgentText.Text, Is.EqualTo("Agent connected: test-agent"));
				string text = "\u0418\u043c\u044f \"x\"\n\u0441\u043e \u0441\u0442\u0440\u043e\u043a\u043e\u0439 <b>&";
				var edited = Call("edit_view", "view", "App.Other", "task", "Text", "operations", new[] { Op("set", "element", "label1", "name", "LabelProp", "value", text) });
				Assert.That(edited["isError"], Is.False, Text(edited));
				Assert.That(opened.Root.All().First(n => n.Id == "label1").Markup.Value("LabelProp"), Is.EqualTo(text));
				var picture = Call("get_picture", "view", "App.Other");
				Assert.That(((IDictionary<string, object>)((object[])picture["content"])[1])["mimeType"], Is.EqualTo("image/png"));
				Assert.That(Call("save")["isError"], Is.True);
				WindowPicture.Wait(Task.Delay(300));
				Assert.That(window.AgentBar.IsVisible && window.AgentSaveBox.IsChecked == false);
				Assert.That(window.AgentSaveBox.Content, Is.EqualTo(DesignerModel.PermissionText));
				Assert.That(window.AgentList.Items.Cast<ViewItem>().Select(v => v.Id), Is.EqualTo(new[] { "App.Other" }));
				WindowPicture.Save(window, Path.Combine(TestContext.CurrentContext.WorkDirectory, "agent.png"));
				window.AgentSaveBox.IsChecked = true;
				Assert.That(new UserSettings(settings).AgentMaySave, "remembered for the next start");
				var next = new MainWindow(Paths.Renderer, new UserSettings(settings));
				Assert.That(((DesignerModel)next.DataContext).AgentMaySave);
				next.Close();
				Assert.That(Text(Call("save")), Is.EqualTo("Saved: App.Other"));

				input.Close();
				Assert.That(server.WaitForExit(10000), "the server ends with its agent");
				WindowPicture.Wait(Task.Delay(500));
				Assert.That(window.AgentBar.IsVisible, Is.False);
			} finally {
				if(!server.HasExited)
					server.Kill();
				server.Dispose();
				window.Close();
				Dispatcher.CurrentDispatcher.InvokeShutdown();
			}
		}
	}
}
