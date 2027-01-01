using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace TypeTrail {
    // A journal of committed characters. It never reads a document or imports
    // the text which was present before this input session.
    internal sealed class DirectInputHistory {
        readonly History history;
        readonly Dictionary<string, Session> sessions = new Dictionary<string, Session>();
        sealed class Observation {
            public uint Family,Serial,Thread;
            public readonly StringBuilder Text=new StringBuilder();
            public int Offset;
            public ulong Tick;
            public int Length {get{return Text.Length-Offset;}}
            public bool Prefix(string value,int start,int count) {
                if(count>Length || start+count>value.Length)return false;
                for(int i=0;i<count;i++)if(Text[Offset+i]!=value[start+i])return false;
                return true;
            }
        }
        sealed class ClosedObservation {public Observation Value;public ulong Boundary;}
        sealed class Session {
            public Entry Entry;
            public ulong LastTick;
            public Revision DeletionVersion;
            public int Cursor=-1,Anchor=-1,Length=-1;
            public Indent Leading;
            // The last committed CR belongs to the document, independent of
            // the short-lived duplicate observation list. Zero means unknown.
            public uint CrSerial,CrThread,CrFamily;
            public readonly List<Observation> Unpaired = new List<Observation>();
            public readonly List<ClosedObservation> Closed=new List<ClosedObservation>();
        }
        // A whitespace-only prefix does not create a card. Keep its layout
        // within the same budget as a single, unsplit block of text.
        sealed class Indent {
            readonly StringBuilder value = new StringBuilder();
            int cursor, anchor;
            bool clipped;
            public void SelectAll() { anchor=0;cursor=value.Length; }
            public void Move(bool right,bool extend) {
                if(!extend && cursor!=anchor)cursor=right?Math.Max(cursor,anchor):Math.Min(cursor,anchor);
                else cursor=Math.Max(0,Math.Min(value.Length,cursor+(right?1:-1)));
                if(!extend)anchor=cursor;
            }
            public void Delete(bool back) {
                if(cursor==anchor)Move(!back,true);
                Replace("",Int32.MaxValue);
            }
            public void Replace(string text,int limit) {
                int start=Math.Min(cursor,anchor),count=Math.Abs(cursor-anchor);
                if(count==value.Length && count!=0)clipped=false;
                if(count>0)value.Remove(start,count);
                if(start!=value.Length)value.Insert(start,text);
                else if(text.Length<=4096)value.Append(text);
                else {
                    // Avoid one very large contiguous first chunk: trimming
                    // one unit from its head would repeatedly move the rest.
                    const int chunk=4096;
                    for(int offset=0;offset<text.Length;offset+=chunk)
                        value.Append(text,offset,Math.Min(chunk,text.Length-offset));
                }
                int trim=Math.Max(0,value.Length-limit);
                if(trim>0){value.Remove(0,trim);clipped=true;}
                cursor=anchor=Math.Max(0,start+text.Length-trim);
            }
            public Entry Materialize(Session session,string source) {
                if(Math.Abs(cursor-anchor)==value.Length && value.Length!=0)
                    return new Entry {Source=source,Text="",InputOnly=true};
                session.Cursor=cursor;session.Anchor=anchor;
                return new Entry {Source=source,Text=value.ToString(),InputOnly=true,Truncated=clipped};
            }
        }
        static void SaveBeforeEdit(Session session) {
            var entry=session.Entry;if(entry==null || String.IsNullOrEmpty(entry.Text) || session.DeletionVersion!=null)return;
            session.DeletionVersion=entry.PriorVersion();
        }
        void FinishEdit(Session session,Entry entry,bool oversized=false) {
            // The complete pre-edit draft may temporarily exceed the budget.
            // A selection replacement can free space just like deletion. Offer
            // the original snapshot to Trim before ending the editing run.
            var before=session.DeletionVersion;
            if(before!=null && !entry.Versions.Contains(before)) {
                // Another card may have shortened this cleared draft. Replace
                // only our own derived suffix when the full draft fits again.
                if(before.Origin!=null && before.Text.Length<=history.Limit-(oversized?0:entry.Text.Length) &&
                   entry.Versions.RemoveAll(v=>v!=null && v.Origin==before.Origin)>0)
                    entry.Truncated=before.Origin.WasTruncated;
                entry.Versions.Insert(0,before);
            }
            entry.Updated=DateTime.Now;
            history.Entries.Remove(entry);
            // A final grapheme bigger than the whole budget has no readable
            // suffix. Keep a detached old draft instead of dropping both.
            if(oversized) {
                int i=entry.Versions.FindIndex(v=>v!=null && !String.IsNullOrEmpty(v.Text) && v.Text.Length<=history.Limit);
                if(i>=0) {
                    entry=entry.CopyForPanelSave();
                    entry.Text=entry.Versions[i].Text;entry.Updated=entry.Versions[i].Saved;
                    entry.Versions.RemoveAt(i);
                    entry.PreviousVersion=entry.Truncated=true;
                }
                Retire(session);
            }
            history.Entries.Insert(0,entry);
            session.Length=entry.Text.Length;history.Trim();
        }
        bool EditCommand(Session session,CommittedInput input) {
            var entry=session.Entry;
            int key=(int)((input.Flags>>17)&255);bool ctrl=(input.Flags&(1u<<25))!=0,shift=(input.Flags&(1u<<26))!=0;
            if(entry==null) {
                if(session.Leading==null)return false;
                if(ctrl && key==65)session.Leading.SelectAll();
                else if(!ctrl && (key==37 || key==39))session.Leading.Move(key==39,shift);
                else if(!ctrl && key==46)session.Leading.Delete(false);
                else session.Leading=null;
                return false;
            }
            if(session.Cursor<0)session.Cursor=session.Anchor=entry.Text.Length;
            int start=Math.Min(session.Cursor,session.Anchor),end=Math.Max(session.Cursor,session.Anchor);
            if(ctrl && key==65){session.Anchor=0;session.Cursor=entry.Text.Length;return false;}
            if(!ctrl && (key==37 || key==39)) {
                int next;
                if(!shift && start!=end)next=key==37?start:end;
                else if(key==37 && session.Cursor>0)next=GraphemeText.LastStart(entry.Text.Substring(0,session.Cursor));
                else if(key==39 && session.Cursor<entry.Text.Length){next=entry.Text.Length;int cursor=session.Cursor;GraphemeText.Scan(entry.Text,delegate(int boundary){if(boundary>cursor && boundary<next)next=boundary;});}
                else {return RetireFragment(session);} // Movement outside owned text cannot be reconstructed.
                session.Cursor=next;if(!shift)session.Anchor=next;return false;
            }
            if(!ctrl && key==46) {
                if(start==end && end<entry.Text.Length){end=entry.Text.Length;int cursor=start;GraphemeText.Scan(entry.Text,delegate(int boundary){if(boundary>cursor && boundary<end)end=boundary;});}
                if(start==end)return false;
                SaveBeforeEdit(session);entry.Text=entry.Text.Remove(start,end-start);session.Cursor=session.Anchor=start;
                FinishEdit(session,entry);return true;
            }
            return RetireFragment(session);
        }
        static bool RetireFragment(Session session) {
            bool changed=session.Entry!=null && !session.Entry.IsCleared && !session.Entry.PreviousVersion;
            if(changed)session.Entry.PreviousVersion=true;
            Retire(session);return changed;
        }
        static void Retire(Session session) {session.Entry=null;session.DeletionVersion=null;session.Cursor=session.Anchor=-1;session.Length=-1;session.Leading=null;session.CrSerial=0;session.Unpaired.Clear();}
        public DirectInputHistory(History value) { history = value; }
        public void Reset() { sessions.Clear(); }
        static string Key(uint pid,ulong window,string field) {return pid+":"+window+"/"+(field??"");}
        public bool RebindField(uint pid,ulong window,string previous,string current) {
            string oldKey=Key(pid,window,previous),newKey=Key(pid,window,current);Session value;
            if(oldKey==newKey || !sessions.TryGetValue(oldKey,out value))return true;
            if(sessions.ContainsKey(newKey))return false;
            sessions.Remove(oldKey);sessions[newKey]=value;return true;
        }
        static bool Nearby(ulong a,ulong b) {return (a>=b?a-b:b-a)<700;}
        static string UniqueText(Session session,CommittedInput input,uint family,string text) {
            session.Closed.RemoveAll(o=>input.Tick>=o.Boundary && input.Tick-o.Boundary>5000);
            int delayed=0;
            if(family==16 && input.OriginTick!=0) {
                while(delayed<text.Length) {
                    int closedAlias=session.Closed.FindIndex(o=>input.OriginTick<o.Boundary && input.OriginTick<=o.Value.Tick && o.Value.Tick<=o.Boundary &&
                        o.Value.Prefix(text,delayed,Math.Min(o.Value.Length,text.Length-delayed)));
                    if(closedAlias<0)break;
                    var value=session.Closed[closedAlias].Value;int count=Math.Min(value.Length,text.Length-delayed);value.Offset+=count;delayed+=count;
                    if(value.Length==0)session.Closed.RemoveAt(closedAlias);
                }
                if(delayed>0)return text.Substring(delayed);
            }
            session.Unpaired.RemoveAll(o=>!Nearby(input.Tick,o.Tick));
            // A nonzero token identifies the same actual input activity. Pair
            // equal prefixes one-to-one even when providers split it differently.
            int consumed=0;
            if(input.InputSerial!=0) {
                while(consumed<text.Length) {
                    int found=session.Unpaired.FindIndex(o=>o.Family!=family && o.Serial==input.InputSerial && o.Thread==input.ThreadId && o.Prefix(text,consumed,Math.Min(o.Length,text.Length-consumed)));
                    if(found<0)break;
                    var old=session.Unpaired[found];int count=Math.Min(old.Length,text.Length-consumed);
                    consumed+=count;old.Offset+=count;
                    if(old.Length==0)session.Unpaired.RemoveAt(found);
                }
            }
            if(consumed>0)return text.Substring(consumed);
            // Legacy/tokenless sources retain whole-observation matching. A
            // tokened producer's consecutive chunks are assembled below, so an
            // external whole-word finalization can still pair with that word.
            int alias=session.Unpaired.FindIndex(o=>o.Family!=family &&
                (o.Serial==0 || input.InputSerial==0 || (o.Serial==input.InputSerial && o.Thread==input.ThreadId)) &&
                o.Length==text.Length && o.Prefix(text,0,text.Length));
            if(alias>=0) {session.Unpaired.RemoveAt(alias);return "";}
            return text;
        }
        static void Remember(Session session,CommittedInput input,uint family,string text) {
            Observation last=session.Unpaired.LastOrDefault();
            if(last==null || input.InputSerial==0 || last.Serial!=input.InputSerial || last.Thread!=input.ThreadId || last.Family!=family) {
                if(session.Unpaired.Count>=32)session.Unpaired.RemoveAt(0);
                last=new Observation {Family=family,Serial=input.InputSerial,Thread=input.ThreadId};session.Unpaired.Add(last);
            }
            last.Tick=input.Tick;last.Text.Append(text);
            // Bound retained aliases even if a malformed provider reuses a token.
            if(last.Text.Length>500000) {
                int remove=last.Text.Length-500000;
                if(Char.IsLowSurrogate(last.Text[remove]) && Char.IsHighSurrogate(last.Text[remove-1]))remove++;
                last.Text.Remove(0,remove);last.Offset=Math.Max(0,last.Offset-remove);
            }
        }
        public bool Apply(CommittedInput input, string source) {
            // Native/TSF and UIA can report different callback thread IDs for
            // the same editor window. They still belong to one input journal.
            string key = Key(input.ProcessId,input.Window,input.FieldIdentity);
            Session session;
            if (!sessions.TryGetValue(key, out session)) {
                if (sessions.Count >= 64) sessions.Remove(sessions.OrderBy(p => p.Value.LastTick).First().Key);
                session = new Session(); sessions[key] = session;
            }
            // Removed or trimmed entries cannot be edited; retain alias evidence for delayed duplicate callbacks.
            if(session.Entry!=null && !history.Entries.Contains(session.Entry)) {session.Entry=null;session.DeletionVersion=null;session.CrSerial=0;}
            if(input.Kind!=1)session.CrSerial=0;
            if(session.Entry!=null && session.Length>=0 && session.Entry.Text.Length<session.Length) {
                int removed=session.Length-session.Entry.Text.Length;
                if(session.Cursor>=0)session.Cursor=Math.Max(0,session.Cursor-removed);
                if(session.Anchor>=0)session.Anchor=Math.Max(0,session.Anchor-removed);
                session.Length=session.Entry.Text.Length;
            }
            if (input.Kind == 3) {
                if((input.Flags&65536)!=0){session.Unpaired.Clear();session.Closed.Clear();return EditCommand(session,input);}
                // Submission may follow a pause. Preserve its already observed
                // native word before expiring the short active pairing window,
                // so a delayed pre-submit UIA final can pair with it once.
                foreach(var observation in session.Unpaired)if(observation.Family!=16)session.Closed.Add(new ClosedObservation {Value=observation,Boundary=input.Tick});
                if(session.Closed.Count>32)session.Closed.RemoveRange(0,session.Closed.Count-32);
                Retire(session); return false;
            }
            foreach(var other in sessions.Values)if(input.Tick>=other.LastTick && input.Tick-other.LastTick>=700)other.Unpaired.Clear();
            // Idle time separates a new insertion into another card, but does
            // not undo ownership of this editor's existing captured draft.
            // A delayed Backspace must still remove its actual last character.
            if (input.Kind==1 && input.Tick>=session.LastTick && input.Tick-session.LastTick>90000) Retire(session);
            session.LastTick = Math.Max(session.LastTick, input.Tick);
            if (input.Kind == 2) {
                session.Unpaired.Clear();
                session.Closed.Clear();
                Entry current = session.Entry;
                if (current == null || current.Text.Length == 0) {
                    if (session.Leading!=null) session.Leading.Delete(true);
                    return false;
                }
                int cursor=session.Cursor<0?current.Text.Length:Math.Min(session.Cursor,current.Text.Length);
                int anchor=session.Anchor<0?cursor:Math.Min(session.Anchor,current.Text.Length);
                int end=Math.Max(cursor,anchor),last=Math.Min(cursor,anchor);
                if(last==end){if(last==0)return false;last=GraphemeText.LastStart(current.Text.Substring(0,last));}
                // Save the draft before a deletion run, not its shrinking
                // prefixes. New accepted text starts the next editing run.
                if (session.DeletionVersion == null) {
                    session.DeletionVersion = current.PriorVersion();
                }
                string next = current.Text.Remove(last,end-last);
                current.Text = next;
                session.Cursor=session.Anchor=last;
                FinishEdit(session,current);return true;
            }
            string text = History.Normalize(input.Text);
            if (input.Kind != 1 || text.Length == 0) return false;
            uint family = (input.Flags & 32) != 0 ? 32u : (input.Flags & 16) != 0 ? 16u : (input.Flags & 2) != 0 ? 2u : (input.Flags & 4) != 0 ? 4u : 1u;
            // Normalize a CRLF split across chunks of one identified block.
            // Separate edits, unknown block identities and separate providers
            // keep their own line breaks.
            if(input.InputSerial!=0 && input.Text[0]=='\n' && session.CrSerial==input.InputSerial &&
               session.CrThread==input.ThreadId && session.CrFamily==family) {
                session.CrSerial=0;
                text=text.Substring(1);
                if(text.Length==0)return false;
            }
            // Match duplicate observations one-to-one. Reusing the last native
            // word could swallow a second genuine word received only via UIA.
            text=UniqueText(session,input,family,text);
            if(text.Length==0)return false;
            Remember(session,input,family,text);
            session.CrSerial=input.Text.EndsWith("\r",StringComparison.Ordinal)?input.InputSerial:0;
            session.CrThread=input.ThreadId;session.CrFamily=family;
            if(session.Entry!=null && session.Cursor>=0 && session.Anchor>=0 && session.Cursor!=session.Anchor) {
                int start=Math.Min(session.Cursor,session.Anchor);
                if(text.Length==Math.Abs(session.Cursor-session.Anchor) &&
                   String.CompareOrdinal(session.Entry.Text,start,text,0,text.Length)==0) {
                    session.Cursor=session.Anchor=start+text.Length;
                    return false;
                }
                SaveBeforeEdit(session);
            }
            if (session.Entry == null) {
                if (String.IsNullOrWhiteSpace(text)) {
                    if(session.Leading==null)session.Leading=new Indent();
                    session.Leading.Replace(text,history.Limit);
                    return false;
                }
                session.Cursor=session.Anchor=-1;session.Length=-1;
                session.Entry=session.Leading==null ? new Entry { Source=source,Text="",InputOnly=true }
                    : session.Leading.Materialize(session,source);
                session.Leading=null;
            }
            int insert=session.Cursor<0?session.Entry.Text.Length:Math.Min(session.Cursor,session.Entry.Text.Length);
            int from=session.Anchor<0?insert:Math.Min(insert,session.Anchor),to=session.Anchor<0?insert:Math.Max(insert,session.Anchor);
            string body=session.Entry.Text.Remove(from,to-from).Insert(from,text);
            bool oversized=body.Length>history.Limit && GraphemeText.LastStart(body)<body.Length-history.Limit;
            if(oversized && session.Length>=0)SaveBeforeEdit(session);
            session.Entry.Text=body;
            session.Cursor=session.Anchor=from+text.Length;
            FinishEdit(session,session.Entry,oversized);
            session.DeletionVersion=null;
            // A newline may be Shift+Enter or part of a paste. The native
            // boundary event, rather than the character, marks submission.
            return true;
        }
    }
}
