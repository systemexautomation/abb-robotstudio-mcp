using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using ABB.Robotics.Controllers;
using ABB.Robotics.Controllers.ConfigurationDomain;
using Newtonsoft.Json.Linq;
using RobotStudio.API.Internal;

namespace ClaudeBridge
{
    // Creation of I/O signals in the live controller configuration (EIO_SIGNAL) through the
    // controller SDK. Works on the running configuration, unlike the .cfg files on disk.
    public partial class ClaudeBridgeAddIn
    {
        // GET /controller/config/signals?nameFilter=
        private object ListConfigSignals(System.Collections.Specialized.NameValueCollection query)
        {
            var filter = query["nameFilter"];
            using (var controller = ConnectToController())
            {
                var type = controller.Configuration.ExternalIO["EIO_SIGNAL"];
                var list = new List<object>();
                foreach (var inst in type.GetInstances())
                {
                    var name = Convert.ToString(inst.GetAttribute("Name"));
                    if (!string.IsNullOrEmpty(filter) && name.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0) continue;
                    list.Add(new
                    {
                        name,
                        signalType = Convert.ToString(inst.GetAttribute("SignalType")),
                        access = SafeAttr(inst, "Access"),
                        device = SafeAttr(inst, "Device")
                    });
                }
                return new { count = list.Count, signals = list };
            }
        }

        private static string SafeAttr(Instance inst, string attr)
        {
            try { return Convert.ToString(inst.GetAttribute(attr)); } catch { return null; }
        }

        // Wait for a Task while keeping the UI thread's message loop alive (its continuations may need it).
        private static void PumpUntilDone(Task task, int seconds, string what)
        {
            var deadline = DateTime.UtcNow.AddSeconds(seconds);
            while (!task.IsCompleted && DateTime.UtcNow < deadline)
            {
                System.Windows.Forms.Application.DoEvents();
                System.Threading.Thread.Sleep(5);
            }
            if (!task.IsCompleted) throw new Exception(what + " did not finish within " + seconds + " s");
            task.GetAwaiter().GetResult(); // rethrows the original exception
        }

        // POST /controller/config/signals  {"signals":[{"name":"doFormat1","type":"DO","access":"All"}]}
        // Creates missing signals only (existing ones are reported, never modified).
        // A restart of the controller is usually needed before the new signals are usable.
        //
        // RobotWare 8 has no mastership service. Two routes to obtain write access to the configuration:
        //  1. RobotStudio's own controller connection (the one the Controller tab uses), through
        //     ExecuteWithMastershipResource(CFG, ...);
        //  2. a separate SDK connection registered as a control station.
        private object CreateConfigSignals(string body)
        {
            var req = JObject.Parse(body ?? "{}");
            var arr = req["signals"] as JArray;
            if (arr == null || arr.Count == 0) throw new Exception("Required: signals (non-empty array)");

            // Checked up front: the names also go into a .cfg text on the SDK route
            foreach (JObject s in arr)
            {
                var name = (string)s["name"];
                if (string.IsNullOrWhiteSpace(name) || !System.Text.RegularExpressions.Regex.IsMatch(name, "^[A-Za-z][A-Za-z0-9_]{0,31}$"))
                    throw new Exception("Invalid signal name '" + name + "': a letter, then letters, digits or _, 32 characters at most");
                var sigType = (string)s["type"] ?? "DO";
                if (!new[] { "DI", "DO", "AI", "AO", "GI", "GO" }.Contains(sigType)) throw new Exception("Invalid signal type '" + sigType + "' for " + name);
                var access = (string)s["access"] ?? "All";
                if (!System.Text.RegularExpressions.Regex.IsMatch(access, "^[A-Za-z0-9_]{1,32}$")) throw new Exception("Invalid access '" + access + "' for " + name);
            }

            var created = new List<string>();
            var existing = new List<string>();

            void Write(Controller controller)
            {
                var type = controller.Configuration.ExternalIO["EIO_SIGNAL"];
                var known = new HashSet<string>(type.GetInstances().Select(i => Convert.ToString(i.GetAttribute("Name"))), StringComparer.OrdinalIgnoreCase);
                foreach (JObject s in arr)
                {
                    var name = (string)s["name"];
                    var sigType = (string)s["type"] ?? "DO";
                    var access = (string)s["access"] ?? "All";
                    if (known.Contains(name) || created.Contains(name)) { if (!existing.Contains(name)) existing.Add(name); continue; }
                    var inst = type.Create(name);
                    inst.SetAttribute("SignalType", sigType);
                    if (!string.IsNullOrEmpty(access)) inst.SetAttribute("Access", access);
                    created.Add(name);
                }
            }

            string route = null;
            var errors = new List<string>();

            // Route 1: RobotStudio's own connection
            try
            {
                var vc = GetController();
                var conn = vc.ControllerConnection;
                var own = conn?.RobConnection as Controller;
                if (own == null) throw new Exception("RobotStudio's controller connection is not available (RobConnection = "
                    + (conn?.RobConnection?.GetType().Name ?? "null") + ")");
                var task = conn.ExecuteWithMastershipResource(ApiMastershipResource.CFG, () =>
                {
                    Write(own);
                    return Task.CompletedTask;
                });
                PumpUntilDone(task, 25, "Configuration write through RobotStudio's connection");
                route = "RobotStudio connection";
            }
            catch (Exception ex)
            {
                errors.Add("RobotStudio connection: " + (ex is AggregateException ae && ae.InnerException != null ? ae.InnerException.Message : ex.Message));
            }

            // Route 2: separate SDK connection, with mastership on the configuration (RobotWare 6 / 7)
            // or registered as a control station holding write access (RobotWare 8)
            if (route == null && created.Count == 0)
            {
                try
                {
                    // RobotWare 7 refuses attributes on an instance created in the same mastership session
                    // ("Instance does not exist or is write protected") and leaves it half-created: the
                    // missing signals are written as an EIO .cfg text and loaded in Add mode instead.
                    using (var controller = ConnectToController())
                    {
                        var type = controller.Configuration.ExternalIO["EIO_SIGNAL"];
                        var known = new HashSet<string>(type.GetInstances().Select(i => Convert.ToString(i.GetAttribute("Name"))), StringComparer.OrdinalIgnoreCase);
                        var cfg = new System.Text.StringBuilder();
                        cfg.Append("EIO:CFG_1.0:" + controller.RobotWareVersion.Major + ":0::\r\n#\r\nEIO_SIGNAL:\r\n");
                        var toCreate = new List<string>();
                        foreach (JObject s in arr)
                        {
                            var name = (string)s["name"];
                            if (known.Contains(name) || toCreate.Contains(name, StringComparer.OrdinalIgnoreCase)) { if (!existing.Contains(name)) existing.Add(name); continue; }
                            cfg.Append("\r\n      -Name \"" + name + "\" -SignalType \"" + ((string)s["type"] ?? "DO") + "\" -Access \"" + ((string)s["access"] ?? "All") + "\"\r\n");
                            toCreate.Add(name);
                        }
                        if (toCreate.Count == 0) route = "SDK connection (nothing to create)";
                        else
                        {
                            route = "SDK connection, " + LoadStagedCfg(controller, GetController().SystemPath, ".cfg",
                                path => File.WriteAllText(path, cfg.ToString()), LoadMode.Add, null) + ", EIO .cfg loaded in Add mode";
                            created.AddRange(toCreate);
                        }
                    }
                }
                catch (Exception ex)
                {
                    errors.Add("SDK connection: " + ex.Message);
                }
            }

            if (route == null)
                throw new Exception("No route gave write access to the configuration. " + string.Join(" | ", errors.Select(e => e.Split('\n')[0])));

            return new
            {
                success = true,
                route,
                created,
                alreadyExisting = existing,
                note = created.Count > 0 ? "Restart the controller (warm start) to activate the new signals." : "Nothing to create."
            };
        }

        // POST /controller/config/load  {"path":"C:\\...\\EIO.cfg","mode":"add|replace|resetAndAdd"}
        // Loads a .cfg file like RobotStudio's Load Parameters. The file's domain (EIO, MOC, SYS...) comes
        // from its header. The controller must be restarted (warm start) for the parameters to apply.
        private object LoadConfigFile(string body)
        {
            var req = JObject.Parse(body ?? "{}");
            var file = (string)req["path"];
            var modeText = (string)req["mode"];
            if (string.IsNullOrWhiteSpace(file)) throw new Exception("Required: path (a .cfg file on the PC)");
            file = Path.GetFullPath(file);
            if (!File.Exists(file)) throw new Exception("File not found: " + file);
            ABB.Robotics.Controllers.ConfigurationDomain.LoadMode mode;
            switch ((modeText ?? "").Trim().ToLowerInvariant())
            {
                case "add": mode = ABB.Robotics.Controllers.ConfigurationDomain.LoadMode.Add; break;
                case "replace": mode = ABB.Robotics.Controllers.ConfigurationDomain.LoadMode.Replace; break;
                case "resetandadd": mode = ABB.Robotics.Controllers.ConfigurationDomain.LoadMode.ResetAndAdd; break;
                default: throw new Exception("Required: mode = add (keep existing instances), replace (replace duplicates) " +
                    "or resetAndAdd (delete the domain's existing parameters first). No default.");
            }
            var header = File.ReadLines(file).FirstOrDefault(l => !string.IsNullOrWhiteSpace(l))?.Trim() ?? "";
            if (!header.Contains(":CFG_"))
                throw new Exception("Not a controller configuration file (first line: " + header + ").");

            var rsCtrl = GetController();
            using (var controller = ConnectToController())
            {
                var route = LoadStagedCfg(controller, rsCtrl.SystemPath, Path.GetExtension(file), path => File.Copy(file, path, true), mode, header);
                return new
                {
                    success = true,
                    controller = rsCtrl.Name,
                    file,
                    domainHeader = header,
                    mode = mode.ToString(),
                    route,
                    note = "Parameters loaded. Restart the controller (warm start) to apply them.",
                };
            }
        }

        // Loads a .cfg file into the controller's configuration under write access; returns the route used.
        // The controller reads the file from its own file system: writeFile puts it into HOME for the load,
        // then it is removed. Configuration.Load wants the file's full path ($HOME/... is refused).
        private static string LoadStagedCfg(Controller controller, string systemPath, string extension, Action<string> writeFile,
            LoadMode mode, string header)
        {
            var home = Path.Combine(systemPath, "HOME");
            Directory.CreateDirectory(home);
            var stagedPath = Path.Combine(home, "cl" + DateTime.Now.ToString("HHmmssfff") + (string.IsNullOrEmpty(extension) ? ".cfg" : extension));
            writeFile(stagedPath);
            try
            {
                return WithWriteAccess(controller, () => controller.Configuration.Load(stagedPath.Replace('\\', '/'), mode),
                    () => Mastership.Request(controller.Configuration));
            }
            catch (Exception ex) when (ex.Message.Contains("CFG_VERSION") || ex.Message.Contains("C004A40A"))
            {
                throw new Exception("The file's header (" + (header ?? File.ReadLines(stagedPath).FirstOrDefault()) + ") does not fit RobotWare " +
                    controller.RobotWareVersion + ": its third field must be the RobotWare major version, e.g. EIO:CFG_1.0:" +
                    controller.RobotWareVersion.Major + ":0:: (" + ex.Message.Split('\n')[0] + ")");
            }
            finally { try { File.Delete(stagedPath); } catch { } }
        }
    }
}
