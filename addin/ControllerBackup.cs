using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using ABB.Robotics.Controllers;
using ABB.Robotics.Controllers.Discovery;
using ABB.Robotics.Controllers.RapidDomain;
using Newtonsoft.Json.Linq;

namespace ClaudeBridge
{
    // Backup and restore of a station's virtual controller through the PC SDK.
    //
    // A virtual controller only writes a backup inside its own file system: Controller.Backup to a
    // PC folder outside it reports failure, while "$BACKUP/<name>" works. The backup is therefore
    // made in the controller's BACKUP folder (<system folder>\BACKUP) and moved to the PC folder
    // asked for. A restore copies the PC folder back under BACKUP and restores from there.
    //
    // These routes do not run on the RobotStudio UI thread: a backup takes several seconds and a
    // restore restarts the controller. Only the station lookup goes through the UI thread.
    public partial class ClaudeBridgeAddIn
    {
        private const int BackupTimeoutSeconds = 240;   // under the MCP call timeout (280 s) and fetch's 300 s header limit
        // Staging folder names stay very short: RobotWare refuses backup paths far below the Windows
        // limit ("Too long path"), and a station in a deep project folder leaves little room.
        private const string BackupStagingPrefix = "cb";
        private const string RestoreStagingPrefix = "cr";
        // Longest path RobotWare manages to write while preparing a backup (seen: 241 works, 251 fails)
        private const int RobotWarePathLimit = 248;

        private static string FreeStagingName(string dir, string prefix)
        {
            for (int i = 1; i < 1000; i++)
                if (!Directory.Exists(Path.Combine(dir, prefix + i))) return prefix + i;
            throw new Exception("No free staging folder name " + prefix + "N in " + dir);
        }

        private static bool IsStagingName(string name, string prefix) =>
            System.Text.RegularExpressions.Regex.IsMatch(name, "^" + prefix + "[0-9]{1,3}$");

        // Explains a failed backup: the controller first copies everything into TEMP\backup.NNNNNN,
        // so a deep station folder plus a deep file in HOME goes over RobotWare's path limit.
        private static string BackupFailureHint(BackupTarget t)
        {
            try
            {
                var home = Path.Combine(t.SystemPath, "HOME");
                var tempBase = Path.Combine(t.SystemPath, "TEMP", "backup.000000") + "\\";
                var longest = Directory.GetFiles(home, "*", SearchOption.AllDirectories)
                    .Select(f => f.Substring(t.SystemPath.Length + 1))
                    .OrderByDescending(r => r.Length).FirstOrDefault();
                if (longest != null && tempBase.Length + longest.Length > RobotWarePathLimit)
                    return " Probable cause: path too long for RobotWare while the backup is prepared in " + tempBase +
                           " (" + (tempBase.Length + longest.Length) + " characters, about " + RobotWarePathLimit +
                           " at most) because of " + longest + ". Shorten or move that folder of HOME, or put the station in a shorter folder.";
            }
            catch { }
            return "";
        }

        private static bool IsBackgroundRoute(string path) =>
            path == "/controller/backup" || path == "/controller/restore";

        private object RouteBackground(string path, string method, string body, System.Collections.Specialized.NameValueCollection query)
        {
            if (method != "POST") throw new Exception("POST required");
            var data = string.IsNullOrWhiteSpace(body) ? new JObject() : JObject.Parse(body);
            var target = ResolveBackupTarget(RequestedController(query, body));
            return path == "/controller/backup" ? BackupController(target, data) : RestoreController(target, data);
        }

        private sealed class BackupTarget
        {
            public string Name;
            public string SystemId;
            public string SystemPath;     // the virtual controller's system folder on the PC
            public string StationFile;
        }

        private BackupTarget ResolveBackupTarget(string controller)
        {
            return RunOnUIThread(() =>
            {
                _requestController = controller;
                try
                {
                    var vc = GetController();
                    return new BackupTarget
                    {
                        Name = vc.Name,
                        SystemId = vc.SystemId,
                        SystemPath = vc.SystemPath,
                        StationFile = GetActiveStation().FileInfo?.FullName,
                    };
                }
                finally { _requestController = null; }
            });
        }

        private static Controller ConnectBackupTarget(BackupTarget t)
        {
            var scanner = new NetworkScanner();
            scanner.Scan();
            ControllerInfo info = null;
            try { info = scanner.Find(new Guid(t.SystemId)); } catch { }
            if (info == null)
                info = scanner.GetControllers().FirstOrDefault(c => c.Name.Equals(t.Name, StringComparison.OrdinalIgnoreCase));
            if (info == null)
                throw new Exception("Controller '" + t.Name + "' not found on the network scan. Is the virtual controller started?");
            var controller = Controller.Connect(info, ConnectionType.Standalone, false);
            controller.Logon(UserInfo.DefaultUser);
            return controller;
        }

        // Default folder for backups: <project>\Backups, where <project> is the station's folder
        // (its parent when the station file sits in a "Station" subfolder, as in a RobotStudio project).
        private static string DefaultBackupRoot(BackupTarget t)
        {
            if (string.IsNullOrEmpty(t.StationFile))
                throw new Exception("The station has never been saved: give 'path' (a PC folder for the backup).");
            var dir = Path.GetDirectoryName(t.StationFile);
            if (string.Equals(Path.GetFileName(dir), "Station", StringComparison.OrdinalIgnoreCase))
                dir = Path.GetDirectoryName(dir);
            return Path.Combine(dir, "Backups");
        }

        private static string ControllerBackupDir(BackupTarget t)
        {
            if (string.IsNullOrEmpty(t.SystemPath) || !Directory.Exists(t.SystemPath))
                throw new Exception("System folder of controller '" + t.Name + "' not found (" + t.SystemPath + ").");
            return Path.Combine(t.SystemPath, "BACKUP");
        }

        private static bool IsBackupFolder(string dir) =>
            File.Exists(Path.Combine(dir, "BACKINFO", "backinfo.txt"));

        private static void CopyDirectory(string from, string to)
        {
            Directory.CreateDirectory(to);
            foreach (var f in Directory.GetFiles(from))
                File.Copy(f, Path.Combine(to, Path.GetFileName(f)));
            foreach (var d in Directory.GetDirectories(from))
                CopyDirectory(d, Path.Combine(to, Path.GetFileName(d)));
        }

        private static void MoveDirectory(string from, string to)
        {
            // Directory.Move fails across volumes: copy then delete in that case
            if (string.Equals(Path.GetPathRoot(Path.GetFullPath(from)), Path.GetPathRoot(Path.GetFullPath(to)),
                    StringComparison.OrdinalIgnoreCase))
                Directory.Move(from, to);
            else
            {
                CopyDirectory(from, to);
                Directory.Delete(from, true);
            }
        }

        private static object FolderSummary(string dir)
        {
            var files = Directory.GetFiles(dir, "*", SearchOption.AllDirectories);
            return new { files = files.Length, sizeKb = Math.Round(files.Sum(f => new FileInfo(f).Length) / 1024.0, 1) };
        }

        private static bool RapidRunning(Controller c)
        {
            try { return c.Rapid.ExecutionStatus == ExecutionStatus.Running; }
            catch { return false; }
        }

        // ── POST /controller/backup ─────────────────────────────────────────
        // { controller?, path?: PC folder to create (must not exist), name?: folder name under
        //   <project>\Backups when path is absent }
        private object BackupController(BackupTarget t, JObject data)
        {
            string dest = (string)data["path"];
            if (string.IsNullOrWhiteSpace(dest))
            {
                var name = (string)data["name"];
                if (string.IsNullOrWhiteSpace(name))
                    name = t.Name + "_" + DateTime.Now.ToString("yyyy-MM-dd_HHmmss");
                if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                    throw new Exception("Invalid backup name: " + name);
                dest = Path.Combine(DefaultBackupRoot(t), name);
            }
            dest = Path.GetFullPath(dest);
            if (Directory.Exists(dest) || File.Exists(dest))
                throw new Exception("The destination already exists: " + dest + ". Give another path or name.");

            var ctrlBackupDir = ControllerBackupDir(t);
            var staging = FreeStagingName(ctrlBackupDir, BackupStagingPrefix);
            var stagingDir = Path.Combine(ctrlBackupDir, staging);
            var sw = Stopwatch.StartNew();

            using (var controller = ConnectBackupTarget(t))
            {
                if (controller.BackupInProgress)
                    throw new Exception("A backup is already in progress on controller '" + t.Name + "'.");

                bool succeeded = false;
                using (var done = new ManualResetEventSlim(false))
                {
                    EventHandler<BackupEventArgs> onDone = (s, e) => { succeeded = e.Succeeded; done.Set(); };
                    controller.BackupCompleted += onDone;
                    try
                    {
                        try { controller.Backup("$BACKUP/" + staging); }
                        catch (Exception ex) when (ex.Message.Contains("Too long path") || ex.Message.Contains("PATH_TOO_LONG"))
                        {
                            throw new Exception("RobotWare refuses the backup path as too long: " + stagingDir +
                                ". The station's folder is too deep; move the project to a shorter folder.");
                        }
                        if (!done.Wait(TimeSpan.FromSeconds(BackupTimeoutSeconds)))
                            throw new Exception("The backup did not finish within " + BackupTimeoutSeconds + " s.");
                    }
                    finally { controller.BackupCompleted -= onDone; }
                }
                if (!succeeded || !IsBackupFolder(stagingDir))
                {
                    try { if (Directory.Exists(stagingDir)) Directory.Delete(stagingDir, true); } catch { }
                    throw new Exception("The controller reported a failed backup (its event log says why: rws_event_log)." +
                        BackupFailureHint(t));
                }
            }

            Directory.CreateDirectory(Path.GetDirectoryName(dest));
            MoveDirectory(stagingDir, dest);
            return new
            {
                success = true,
                controller = t.Name,
                path = dest,
                durationS = Math.Round(sw.Elapsed.TotalSeconds, 1),
                content = FolderSummary(dest),
            };
        }

        // ── POST /controller/restore ────────────────────────────────────────
        // { controller?, path: backup folder on the PC, confirm: true,
        //   include?: "all" | "configuration" | "modules", ignoreMismatches?: ["SystemId", ...] | "all",
        //   checkOnly?: bool }
        private object RestoreController(BackupTarget t, JObject data)
        {
            string src = (string)data["path"];
            if (string.IsNullOrWhiteSpace(src)) throw new Exception("'path' (the backup folder on the PC) is required.");
            src = Path.GetFullPath(src);
            if (!Directory.Exists(src)) throw new Exception("Backup folder not found: " + src);
            if (!IsBackupFolder(src)) throw new Exception("Not a controller backup (no BACKINFO\\backinfo.txt): " + src);

            var includes = ParseRestoreIncludes((string)data["include"]);
            var ignores = ParseRestoreIgnores(data["ignoreMismatches"]);
            bool checkOnly = data["checkOnly"]?.Value<bool>() ?? false;
            bool confirm = data["confirm"]?.Value<bool>() ?? false;
            if (!checkOnly && !confirm)
                throw new Exception("A restore replaces the controller's program and configuration and restarts it. " +
                    "Call again with confirm: true (or checkOnly: true to only check the backup against the controller).");

            var ctrlBackupDir = ControllerBackupDir(t);
            // Staging copies of earlier restores: the controller restarted since, they can go
            foreach (var old in Directory.GetDirectories(ctrlBackupDir))
                if (IsStagingName(Path.GetFileName(old), RestoreStagingPrefix) && IsBackupFolder(old))
                    try { Directory.Delete(old, true); } catch { }
            var staging = FreeStagingName(ctrlBackupDir, RestoreStagingPrefix);
            var stagingDir = Path.Combine(ctrlBackupDir, staging);
            CopyDirectory(src, stagingDir);

            bool restoreStarted = false;
            try
            {
                using (var controller = ConnectBackupTarget(t))
                {
                    if (controller.BackupInProgress)
                        throw new Exception("A backup is in progress on controller '" + t.Name + "'.");

                    var info = controller.CheckRestore2("$BACKUP/" + staging, includes, ignores,
                        RestoreIncludeSafetySettings.None, RestoreIncludeUasSettings.None);
                    var mismatches = info.Mismatches.ToString();
                    var blocking = MismatchesNotIgnored(info.Mismatches, ignores);
                    var check = new
                    {
                        result = info.Result.ToString(),
                        mismatches,
                        blockingMismatches = blocking,
                        data = info.Data,
                    };
                    if (checkOnly)
                        return new { success = true, checkOnly = true, controller = t.Name, path = src, include = includes.ToString(), check };
                    if (info.Result != RestoreResult.Success && info.Result != RestoreResult.Mismatch)
                        throw new Exception("The controller refuses this backup: " + info.Result +
                            (string.IsNullOrEmpty(info.Data) ? "" : " (" + info.Data + ")") + ". Restore not started.");
                    if (blocking.Count > 0)
                        throw new Exception("The backup does not match controller '" + t.Name + "' (" + string.Join(", ", blocking) +
                            "). Restore refused. To restore anyway, pass ignoreMismatches with these names.");
                    if (RapidRunning(controller))
                        throw new Exception("RAPID is running on controller '" + t.Name + "'. Stop the program (or the simulation) first.");

                    WithWriteAccess(controller, () => controller.Restore("$BACKUP/" + staging, includes, ignores));
                    restoreStarted = true;
                    return new
                    {
                        success = true,
                        controller = t.Name,
                        path = src,
                        include = includes.ToString(),
                        check,
                        message = "Restore started: controller '" + t.Name + "' restarts. Wait until it is back " +
                                  "(rs_controller_status / rws_controller_status) before using it.",
                    };
                }
            }
            finally
            {
                // The controller reads the staging copy while it restarts: keep it then, it is removed at the next restore
                if (!restoreStarted)
                    try { Directory.Delete(stagingDir, true); } catch { }
            }
        }

        // Write access for a restore: mastership on RobotWare 6 / 7; RobotWare 8 has no mastership
        // ("Functionality currently not enabled") and wants a registered control station holding write access.
        private static void WithWriteAccess(Controller controller, Action action)
        {
            Mastership mastership = null;
            try { mastership = Mastership.Request(controller); }
            catch (Exception ex) when (ex.Message.Contains("not enabled") || ex.Message.Contains("C0048409"))
            {
                var cs = controller.ControlStation;
                var status = cs.WriteAccessStatus;
                if (status.Held && !status.HeldByMe)
                    throw new Exception("Write access is held by the control station \"" + status.HeldByName +
                        "\" (FlexPendant or another client). Release it there, then retry.");
                cs.Register("ClaudeBridge", "{" + Guid.NewGuid() + "}", (uint)new Random().Next(1, int.MaxValue), true);
                cs.RequestWriteAccess();
                try { action(); }
                finally { try { cs.ReleaseWriteAccess(); } catch { } }
                return;
            }
            using (mastership) action();
        }

        private static RestoreIncludes ParseRestoreIncludes(string s)
        {
            switch ((s ?? "all").Trim().ToLowerInvariant())
            {
                case "all": return RestoreIncludes.All;
                case "configuration": case "cfg": case "config": return RestoreIncludes.Configuration;
                case "modules": return RestoreIncludes.Modules;
                default: throw new Exception("include must be all, configuration or modules (got '" + s + "').");
            }
        }

        private static RestoreIgnores ParseRestoreIgnores(JToken t)
        {
            if (t == null || t.Type == JTokenType.Null) return RestoreIgnores.None;
            IEnumerable<string> names = t.Type == JTokenType.Array ? t.Values<string>() : new[] { (string)t };
            var r = RestoreIgnores.None;
            foreach (var n in names)
            {
                if (!Enum.TryParse(n.Replace("-", ""), true, out RestoreIgnores v))
                    throw new Exception("Unknown mismatch '" + n + "'. Use: " + string.Join(", ", Enum.GetNames(typeof(RestoreIgnores))));
                r |= v;
            }
            return r;
        }

        // Mismatches the caller did not ask to ignore (RestoreMismatches and RestoreIgnores share their names)
        private static List<string> MismatchesNotIgnored(RestoreMismatches m, RestoreIgnores ignores)
        {
            var list = new List<string>();
            if (ignores == RestoreIgnores.All) return list;
            foreach (RestoreMismatches flag in Enum.GetValues(typeof(RestoreMismatches)))
            {
                if (flag == RestoreMismatches.None || !m.HasFlag(flag)) continue;
                if (Enum.TryParse(flag.ToString(), out RestoreIgnores ig) && ignores.HasFlag(ig)) continue;
                list.Add(flag.ToString());
            }
            return list;
        }
    }
}
