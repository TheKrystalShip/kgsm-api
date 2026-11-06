using TheKrystalShip.Api.Services.Auth;
using TheKrystalShip.KGSM.ComponentConfig;

// The actions this API performs itself, which TheKrystalShip.KGSM.ComponentConfig writes into
// deploy/kgsm-api.leaf.actions.json. Each is checked where its surface is served (ActionIds names the
// gates); the engine's and every leaf's actions are declared in their own manifests.
//
// The assistant plugin holds no manifest of its own: it is a plain plugin beside the panel, and the
// actions it checks (`assistant:chat` on every route, `assistant:images` on the routes that draw,
// `assistant:conversations.read-any` on the review routes) are declared here, in a namespace of their own, so the node serves them under `assistant`.

[assembly: ExtraActionNamespace("assistant")]

[assembly: Action(ActionIds.HostsRead, "View this host", DeclaredEffect.Read, DeclaredScope.Node)]
[assembly: Action(ActionIds.HostsWrite, "Change this host's label and region", DeclaredEffect.Write, DeclaredScope.Node)]
[assembly: Action(ActionIds.BatchesRead, "View batches", DeclaredEffect.Read, DeclaredScope.Node)]
[assembly: Action(ActionIds.BatchesCancel, "Cancel batches", DeclaredEffect.Execute, DeclaredScope.Node)]
[assembly: Action(ActionIds.AlertsRead, "View alerts", DeclaredEffect.Read, DeclaredScope.Node)]
[assembly: Action(ActionIds.AuditRead, "View the audit log", DeclaredEffect.Read, DeclaredScope.Node)]
[assembly: Action(ActionIds.AuditPersonalFields, "See personal details in the audit log", DeclaredEffect.Read, DeclaredScope.Node)]
[assembly: Action(ActionIds.DiagnosticsRead, "Run diagnostics", DeclaredEffect.Read, DeclaredScope.Node)]
[assembly: Action(ActionIds.LogsRead, "Read this host's service logs", DeclaredEffect.Read, DeclaredScope.Node)]
[assembly: Action(ActionIds.IntegrationsManage, "Manage notification integrations", DeclaredEffect.Write, DeclaredScope.Cluster)]
[assembly: Action(ActionIds.ServicesRead, "View this host's services", DeclaredEffect.Read, DeclaredScope.Node)]
[assembly: Action(ActionIds.ServicesManage, "Connect, disconnect and restart services", DeclaredEffect.Execute, DeclaredScope.Node)]
[assembly: Action(ActionIds.MembersRead, "View the cluster's members", DeclaredEffect.Read, DeclaredScope.Cluster)]
[assembly: Action(ActionIds.MembersManage, "Manage the cluster's members", DeclaredEffect.Write, DeclaredScope.Cluster)]
[assembly: Action(ActionIds.MembersRemove, "Remove members from the cluster", DeclaredEffect.Write, DeclaredScope.Cluster)]
[assembly: Action(ActionIds.PushDevices, "Read your own notifications and register your push devices", DeclaredEffect.Write, DeclaredScope.Node, Self = true)]
[assembly: Action("assistant:chat", "Talk to the assistant", DeclaredEffect.Execute, DeclaredScope.Cluster, Self = true)]
[assembly: Action("assistant:images", "Draw pictures with the assistant", DeclaredEffect.Execute, DeclaredScope.Cluster)]
[assembly: Action("assistant:conversations.read-any", "Read everyone's assistant conversations", DeclaredEffect.Read, DeclaredScope.Cluster, Self = true)]
