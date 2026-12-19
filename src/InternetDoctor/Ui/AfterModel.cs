using System.Collections.Generic;
using System.Linq;
using InternetDoctor.Fixing;
using InternetDoctor.Judging;
using InternetDoctor.Model;

namespace InternetDoctor.Ui
{
    internal sealed record AfterItem(string Subject, string Word, string Sentence, bool IsGood);

    /// <summary>고치거나 되돌린 뒤의 화면. undo는 끝난 뒤에 다시 읽은 기록이다. 되돌리기는 지금 할 수 있을 때만 권한다.</summary>
    internal sealed class AfterModel
    {
        AfterModel(bool isFix, string title, string? body, bool isUndoAdvised, IReadOnlyList<AfterItem> items)
        {
            IsFix = isFix;
            Title = title;
            Body = body;
            IsUndoAdvised = isUndoAdvised;
            Items = items;
        }

        public bool IsFix { get; }
        public string Title { get; }
        public string? Body { get; }
        /// <summary>되돌리기를 이 화면의 주된 단추로 보일지.</summary>
        public bool IsUndoAdvised { get; }
        public IReadOnlyList<AfterItem> Items { get; }

        public static AfterModel ForFix(FixRun run, UndoState undo)
        {
            var items = run.Results.Select(r => new AfterItem(Copy.Subject(r.Id), Copy.OutcomeWord(r),
                Copy.OutcomeSentence(r, MayBeChanged(r, undo.File)), r.Outcome == Outcome.Improved)).ToList();
            bool canUndo = undo.Ready.Count > 0;
            if (run.StillOffline)
            {
                // 원래 안 되던 인터넷을 바꾼 설정 탓으로 돌리지 않는다
                string offline = undo.File.Unreadable ? Copy.StillOfflineUnreadable
                    : !run.WasOnline ? (canUndo ? Copy.AlreadyOfflineWithUndo : Copy.AlreadyOffline)
                    : canUndo ? Copy.StillOfflineWithUndo : Copy.StillOfflineRouter;
                return new AfterModel(true, OfflineTitle(run), offline, canUndo && run.WasOnline, items);
            }

            int improved = run.Results.Count(r => r.Outcome == Outcome.Improved);
            int changed = run.Results.Count(r => r.Outcome == Outcome.NoChange || r.Outcome == Outcome.ChangedUnmeasured);
            var worthUndoing = run.Results.Where(r => IsReady(r, undo)
                && (r.Outcome == Outcome.NoChange || (r.Outcome == Outcome.Failed && MayBeChanged(r, undo.File)))).ToList();
            bool isSilent = worthUndoing.Any(Copy.IsSilentServer); // 웹 전체가 멈출 수 있어 좋아진 것이 있어도 되돌리기가 먼저다
            string? body = isSilent ? (improved > 0 ? Copy.UndoSilentServerMixed : Copy.UndoSilentServer)
                : worthUndoing.Count > 0 ? (improved > 0 ? Copy.UndoAdvisedMixed : Copy.UndoAdvised)
                : canUndo ? Copy.UndoPossible : null;
            return new AfterModel(true, Copy.AfterFixTitle(improved, changed, run.Results.Count), body, isSilent || (worthUndoing.Count > 0 && improved == 0), items);
        }

        static string OfflineTitle(FixRun run) => run.WasOnline ? Copy.StillOfflineTitle : Copy.AlreadyOfflineTitle;

        /// <summary>확인되지 않은 기록이 남았거나 기록을 읽지 못하면, 실패했어도 그대로라고 말할 수 없다.</summary>
        static bool MayBeChanged(FixResult r, UndoLoad undo) => undo.Unreadable || undo.Entries.Any(e => IsOf(r, e) && !e.Confirmed);

        /// <summary>바로 이 설정을 지금 되돌릴 수 있는지.</summary>
        static bool IsReady(FixResult r, UndoState undo) => undo.Ready.Any(e => IsOf(r, e));

        /// <summary>이 결과의 기록인지. 같은 문제라도 어댑터가 다르면 다른 설정이다.</summary>
        static bool IsOf(FixResult r, UndoEntry e) => r.Target == null ? e.Id == r.Id : UndoStore.IsSameTarget(e, r.Target);

        public static AfterModel ForUndo(FixRun run, UndoState undo)
        {
            var items = run.Results.Select(r => new AfterItem(Copy.Subject(r.Id), Copy.UndoWord(r.Outcome), Copy.UndoSentence(r.Outcome, IsReady(r, undo)), IsUndone(r)))
                .Concat(run.Skipped.Select(s => new AfterItem(Copy.Subject(s.Id), Copy.UndoSkippedWord, Copy.SkippedSentence(s.Check), false))).ToList();
            int worthRetrying = undo.Ready.Count;
            if (run.StillOffline && run.IsOriginalDnsSilent)
            {
                // 인터넷이 안 되는 까닭을 아니, 공유기나 남은 되돌리기가 아니라 다시 검사를 권한다
                bool isAllUndone = items.All(i => i.IsGood) && !undo.File.Unreadable && !undo.File.Damaged && undo.File.Entries.Count == 0;
                return new AfterModel(false, Copy.StillOfflineTitle, isAllUndone ? Copy.UndoneServerSilent : Copy.UndonePartlyServerSilent, false, items);
            }
            if (run.StillOffline)
                return new AfterModel(false, OfflineTitle(run), undo.File.Unreadable ? Copy.StillOfflineUnreadable
                    : worthRetrying > 0 ? Copy.StillOfflineUndoLeft(worthRetrying) : Copy.StillOfflineRouter, worthRetrying > 0, items);

            string title = items.Any(i => !i.IsGood) ? Copy.UndoIncomplete
                : undo.File.Unreadable || undo.File.Damaged || undo.File.Entries.Count > 0 ? Copy.UndoFinished
                : items.Count == 0 ? Copy.NothingToUndo : Copy.AllUndone;
            return new AfterModel(false, title, undo.File.Unreadable ? Copy.UndoNotSure : worthRetrying > 0 ? Copy.UndoLeft(worthRetrying) : Copy.UndoNext,
                worthRetrying > 0, items);
        }

        static bool IsUndone(FixResult r) => r.Outcome == Outcome.ChangedUnmeasured;
    }
}
