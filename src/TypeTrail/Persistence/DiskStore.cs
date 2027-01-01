using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;

namespace TypeTrail {
    public sealed class DiskStore {
        public readonly string Folder;
        public string Error;
        readonly JavaScriptSerializer json = new JavaScriptSerializer { MaxJsonLength = 8000000 };
        bool compactHistory;
        bool recoveryBlocked;
        string readError,writeError,settingsError;
        public bool HistoryDeletionFailed { get; private set; }
        // Only a successful read or atomic replacement proves that the next
        // launch will still be paused. A failed settings write is not proof.
        internal bool PausePersisted { get; private set; }
        public bool HistoryWriteFailed { get { return writeError != null; } }
        public bool HistoryReadPending { get { return recoveryBlocked; } }
        public DiskStore(string folder) { Folder = ProfileIdentity.Normalize(folder); Directory.CreateDirectory(Folder); }
        public Settings LoadSettings() {
            for(int attempt=0;;attempt++) {
                try {
                    string raw=File.ReadAllText(Path.Combine(Folder,"settings.json"));
                    var s=json.Deserialize<Settings>(raw);
                    var fields=json.Deserialize<Dictionary<string,object>>(raw);
                    if (!fields.ContainsKey("Paused") || fields["Paused"] == null) s.Paused=true;
                    if (!fields.ContainsKey("CharacterLimit") || fields["CharacterLimit"] == null)
                        s.RecoverArchiveLimit = true;
                    s.Validate(); PausePersisted=s.Paused; return s;
                }
                catch(FileNotFoundException) {
                    PausePersisted=false;
                    return new Settings { Paused=true, RecoverArchiveLimit=true };
                }
                catch(Exception error) {
                    if(attempt<2 && (error is IOException || error is UnauthorizedAccessException)){System.Threading.Thread.Sleep((attempt+1)*50);continue;}
                    throw new IOException(L.T("设置暂时无法读取，原文件未改动，请稍后重试。"),error);
                }
            }
        }
        public void SaveSettings(Settings settings) { TrySaveSettings(settings); }
        public bool TrySaveSettings(Settings settings) {
            try {
                string path = Path.Combine(Folder, "settings.json");
                byte[] settingsBytes = Encoding.UTF8.GetBytes(json.Serialize(settings));
                using (BeginWrite(path)) AtomicWrite(path, settingsBytes);
                PausePersisted = settings.Paused;
                if (Error == settingsError) Error = null;
                settingsError = null;
                return true;
            } catch {
                Error = settingsError = L.T("设置暂时无法保存，请检查数据目录。");
                return false;
            }
        }
        public List<Entry> LoadHistory() {
            string path = Path.Combine(Folder, "history.dat");
            byte[] encrypted;
            try { encrypted=File.ReadAllBytes(path); }
            catch(FileNotFoundException) { ReadSucceeded();compactHistory=false;return new List<Entry>(); }
            catch { return ReadFailed(path); }
            try {
                byte[] clear = ProtectedData.Unprotect(encrypted, null, DataProtectionScope.CurrentUser);
                List<Entry> entries;
                try {
                    compactHistory=HistoryArchiveCodec.IsCompact(clear);
                    entries=(compactHistory?HistoryArchiveCodec.Decode(clear):(json.Deserialize<List<Entry>>(Encoding.UTF8.GetString(clear))??new List<Entry>())).Where(e=>e!=null && e.HasContent).ToList();
                } finally {Array.Clear(clear,0,clear.Length);}
                // Some legacy files contain distinct drafts sharing an ID.
                // Give them stable identities on the next successful save so
                // that restoring or undoing a deletion never drops a draft.
                var identities = new HashSet<string>(StringComparer.Ordinal);
                foreach (var entry in entries) {
                    while (String.IsNullOrEmpty(entry.Id) || !identities.Add(entry.Id))
                        entry.Id = Guid.NewGuid().ToString("N");
                    if(entry.Source==null)entry.Source="Application";
                    if(entry.Text==null)entry.Text="";
                    entry.Created = entry.Created.ToLocalTime(); entry.Updated = entry.Updated.ToLocalTime();
                    entry.Versions = (entry.Versions ?? new List<Revision>()).Where(v => v != null && !String.IsNullOrEmpty(v.Text)).ToList();
                    foreach (var version in entry.Versions) version.Saved = version.Saved.ToLocalTime();
                }
                ReadSucceeded();return entries.OrderByDescending(e=>e.Updated).ToList();
            } catch { return ReadFailed(path); }
        }
        void ReadSucceeded() {
            recoveryBlocked=false;if(Error==readError)Error=null;readError=null;
        }
        List<Entry> ReadFailed(string path) {
            bool first=!recoveryBlocked;recoveryBlocked=true;
            // A backup is recovery material, never permission to overwrite an
            // unreadable original with a partial in-memory history.
            if(first)try {File.Copy(path,Path.Combine(Folder,"history-unreadable-"+DateTime.UtcNow.ToString("yyyyMMddHHmmss")+".dat"),false);}catch{}
            Error=readError=L.T("历史暂时无法读取，原文件已保护，正在重试。");
            return new List<Entry>();
        }
        public bool SaveHistory(List<Entry> entries) {
            if(recoveryBlocked){if(Error==null)Error=readError;return false;}
            return CommitHistory(PrepareHistory(entries));
        }
        // No files, mutable store state or Dispatcher access during preparation.
        internal static byte[] PrepareHistory(List<Entry> entries) {
            try {
                byte[] clear=HistoryArchiveCodec.Encode(entries);
                try{return ProtectedData.Protect(clear,null,DataProtectionScope.CurrentUser);}finally{Array.Clear(clear,0,clear.Length);}
            } catch { return null; }
        }
        internal bool CommitHistory(byte[] encrypted) {
            if(recoveryBlocked){if(Error==null)Error=readError;return false;}
            try {
                if (encrypted == null) throw new InvalidDataException();
                string path = Path.Combine(Folder, "history.dat");
                using (BeginWrite(path)) {
                    if(!compactHistory && !HistoryDeletionFailed && File.Exists(path) && !BackupHistory("before-compact-1.7.4")) {
                        writeError = Error;
                        return false;
                    }
                    AtomicWrite(path, encrypted);
                }
                compactHistory=true;
                HistoryDeletionFailed=false;
                if(Error==writeError)Error=null;writeError=null;
                return true;
            } catch { Error = writeError=L.T("历史暂时无法写入磁盘，本次记录仍保留在内存。"); return false; }
        }
        public bool BackupHistory(string reason) {
            try {
                string source = Path.Combine(Folder, "history.dat");
                if (File.Exists(source)) File.Copy(source, Path.Combine(Folder, "history-" + reason + "-" + DateTime.UtcNow.ToString("yyyyMMddHHmmssfff") + ".dat"), false);
                return true;
            } catch { Error = writeError = L.T("旧历史备份失败，已跳过碎片整理。"); return false; }
        }
        public bool ArchiveSnapshotHistory(bool retainHistoryFile = true,List<Entry> retainedInputs=null) {
            if (!File.Exists(Path.Combine(Folder, "history.dat"))) return true;
            if (!BackupHistory("before-input-only-1.3")) return false;
            if (!retainHistoryFile) { try { DeleteHistory(); return true; } catch { Error = L.T("备份已保存，但旧历史未能移出，已暂停记录。"); return false; } }
            return SaveHistory(retainedInputs??new List<Entry>());
        }
        // Disabled retention must never open, migrate or duplicate an old file.
        // Check only the two active paths. Recovery backups are independent.
        internal bool CheckHistoryRemoval() {
            HistoryDeletionFailed = false;
            foreach (string name in new[] { "history.dat", "history.dat.tmp" }) {
                try { File.GetAttributes(Path.Combine(Folder, name)); }
                catch (FileNotFoundException) { continue; }
                catch (DirectoryNotFoundException) { continue; }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                HistoryDeletionFailed = true;
                break;
            }
            return HistoryDeletionFailed;
        }
        public void DeleteHistory() {
            HistoryDeletionFailed = true;
            string path = Path.Combine(Folder, "history.dat");
            using (BeginWrite(path)) {
                File.Delete(path);
                File.Delete(path + ".tmp");
            }
            HistoryDeletionFailed = false;
            ReadSucceeded();
            if(Error==writeError)Error=null;
            writeError=null;
        }
        // The temp name is shared. Reserve it until commit or cleanup finishes,
        // including replacement retries. Use object lifetime, not mutex ownership,
        // so a reentrant caller also fails without blocking the UI thread.
        internal static IDisposable BeginWrite(string path) {
            bool created;
            var lease = new System.Threading.Mutex(false, ProfileIdentity.Key(path) + "-writer", out created);
            if (created) return lease;
            lease.Dispose();
            throw new IOException("Another operation is writing this file.");
        }
        static void AtomicWrite(string path, byte[] bytes) {
            string temp = path + ".tmp";
            using(var stream=new FileStream(temp,FileMode.Create,FileAccess.Write,FileShare.None)) {stream.Write(bytes,0,bytes.Length);stream.Flush(true);}
            if (File.Exists(path)) ReplaceExisting(temp, path, File.Replace); else File.Move(temp, path);
        }
        // ERROR_UNABLE_TO_REMOVE_REPLACED leaves both original names intact.
        // Retry only that same atomic operation, never remove a destination
        // or fall back to an overwrite. Other failures go to the caller.
        internal static void ReplaceExisting(string temp, string path, Action<string,string,string> replace) {
            for (int attempt=0; ; attempt++) {
                try { replace(temp, path, null); return; }
                catch (IOException error) {
                    if (error.HResult != unchecked((int)0x80070497) || attempt >= 2) throw;
                    System.Threading.Thread.Sleep(attempt == 0 ? 8 : 24);
                }
            }
        }
    }
}
