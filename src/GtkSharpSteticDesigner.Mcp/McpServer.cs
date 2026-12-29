using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Web.Script.Serialization;

namespace GtkSharpSteticDesigner.Mcp
{
	public sealed class ToolResult
	{
		public string Text = "";
		/// <summary>A picture in base64, null if there is none.</summary>
		public string Png;
		public bool IsError;
	}

	/// <summary>
	/// The server side of the Model Context Protocol: one line of JSON-RPC in, at most one line out. Only tools are offered.
	/// Since version 2026-07-28 there is no handshake and each request names its version. Older clients begin with initialize.
	/// </summary>
	public sealed class McpServer
	{
		public const string Version = "2026-07-28";
		private static readonly string[] older = { "2025-11-25", "2025-06-18", "2025-03-26", "2024-11-05" };
		private const string Prefix = "io.modelcontextprotocol/";
		private const string Instructions = "Works with the GtkSharpSteticDesigner window that the user has open: GTK# views described in gui.stetic. Begin with get_status, find a view with list_views, look at it with get_structure and get_picture, "
			+ "and change it with edit_view. A new view is made with create_view. After an edit look at get_picture again. Edits appear in the window at once and stay unsaved: usually the user saves them. Do not edit gui.stetic or the generated code yourself, the designer writes both.";

		private readonly JavaScriptSerializer json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue, RecursionLimit = 200 };
		private readonly Func<string, string, IDictionary<string, object>, ToolResult> call;
		private string client = "agent";

		/// <summary>The call gets the name of the agent, the tool and its arguments.</summary>
		public McpServer(Func<string, string, IDictionary<string, object>, ToolResult> call) => this.call = call;

		private sealed class RpcException : Exception
		{
			public readonly int Code;
			public readonly object Details;

			public RpcException(int code, string message, object details = null) : base(message)
			{
				Code = code;
				Details = details;
			}
		}

		private static Dictionary<string, object> Map(params object[] pairs) => Enumerable.Range(0, pairs.Length / 2).ToDictionary(i => (string)pairs[i * 2], i => pairs[i * 2 + 1]);
		private static object Value(IDictionary<string, object> map, string name) => map != null && map.TryGetValue(name, out var value) ? value : null;
		private static IDictionary<string, object> Child(IDictionary<string, object> map, string name) => Value(map, name) as IDictionary<string, object>;

		/// <summary>Returns null if the message needs no answer.</summary>
		public string Handle(string line)
		{
			object id = null;
			try {
				object parsed;
				try {
					parsed = json.DeserializeObject(line);
				} catch(Exception ex) when(ex is ArgumentException || ex is InvalidOperationException) {
					throw new RpcException(-32700, "Parse error");
				}
				var message = parsed as IDictionary<string, object>;
				string method = Value(message, "method") as string;
				if(message == null || method == null && !message.ContainsKey("result") && !message.ContainsKey("error"))
					throw new RpcException(-32600, "Invalid request");
				id = Value(message, "id");
				// Notifications need no answer. Calls are quick and run one by one, so there is nothing to cancel
				if(method == null || id == null)
					return null;
				return Answer(id, "result", Run(method, Child(message, "params")));
			} catch(RpcException ex) {
				var error = Map("code", ex.Code, "message", ex.Message);
				if(ex.Details != null)
					error["data"] = ex.Details;
				return Answer(id, "error", error);
			} catch(Exception ex) {
				return Answer(id, "error", Map("code", -32603, "message", "Internal error: " + ex.Message));
			}
		}

		// The serializer escapes line breaks inside texts, so the answer is always one line
		private string Answer(object id, string kind, object value) => json.Serialize(Map("jsonrpc", "2.0", "id", id, kind, value));

		private static Dictionary<string, object> ServerInfo => Map("name", "gtksharp-stetic-designer", "title", "GtkSharpSteticDesigner", "version", Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>().InformationalVersion);

		private object Run(string method, IDictionary<string, object> parameters)
		{
			if(method == "initialize")
				return Initialize(parameters);
			var meta = Child(parameters, "_meta");
			bool isModern = meta?.ContainsKey(Prefix + "protocolVersion") == true;
			if(isModern) {
				string asked = Value(meta, Prefix + "protocolVersion") as string;
				if(asked != Version)
					throw new RpcException(-32022, "Unsupported protocol version", Map("supported", new[] { Version }, "requested", asked));
				if(Child(meta, Prefix + "clientCapabilities") == null)
					throw new RpcException(-32602, "Invalid params: _meta has no " + Prefix + "clientCapabilities");
				client = Name(Child(meta, Prefix + "clientInfo")) ?? client;
			} else if(method == "server/discover")
				throw new RpcException(-32602, "Invalid params: _meta has no " + Prefix + "protocolVersion");

			Dictionary<string, object> result;
			switch(method) {
				case "server/discover":
					result = Map("supportedVersions", new[] { Version }, "capabilities", Map("tools", Map()), "instructions", Instructions, "ttlMs", 3600000, "cacheScope", "public");
					break;
				case "tools/list":
					result = Map("tools", ToolList.All.Select(t => t.Describe()).ToArray());
					if(isModern) {
						result["ttlMs"] = 3600000;
						result["cacheScope"] = "public";
					}
					break;
				case "tools/call":
					result = CallTool(parameters);
					break;
				case "ping" when !isModern:
					return Map();
				default:
					throw new RpcException(-32601, "Method not found: " + method);
			}
			if(isModern) {
				result["resultType"] = "complete";
				result["_meta"] = Map(Prefix + "serverInfo", ServerInfo);
			}
			return result;
		}

		private object Initialize(IDictionary<string, object> parameters)
		{
			string asked = Value(parameters, "protocolVersion") as string;
			client = Name(Child(parameters, "clientInfo")) ?? client;
			return Map("protocolVersion", older.Contains(asked) ? asked : older[0], "capabilities", Map("tools", Map()), "serverInfo", ServerInfo, "instructions", Instructions);
		}

		private static string Name(IDictionary<string, object> info) => Value(info, "title") as string ?? Value(info, "name") as string;

		private Dictionary<string, object> CallTool(IDictionary<string, object> parameters)
		{
			string name = Value(parameters, "name") as string;
			var tool = ToolList.All.FirstOrDefault(t => t.Name == name) ?? throw new RpcException(-32602, "Unknown tool: " + name);
			var arguments = Child(parameters, "arguments") ?? new Dictionary<string, object>();
			var extra = arguments.Keys.Except(tool.Arguments).ToList();
			var answer = extra.Count > 0 ? new ToolResult { IsError = true, Text = "Unknown arguments: " + string.Join(", ", extra) } : call(client, name, arguments);
			var content = new List<object>();
			if(answer.Text.Length > 0 || answer.Png == null)
				content.Add(Map("type", "text", "text", answer.Text));
			if(answer.Png != null)
				content.Add(Map("type", "image", "data", answer.Png, "mimeType", "image/png"));
			return Map("content", content, "isError", answer.IsError);
		}
	}
}
