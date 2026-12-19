using System.Collections.Generic;
using System.Linq;
using InternetDoctor.Fixing;
using InternetDoctor.Judging;
using InternetDoctor.Model;

namespace InternetDoctor.Ui
{
    internal sealed record AfterItem(string Subject, string Word, string Sentence, bool IsGood);

    /// <summary>고치거나 되돌린 뒤의 화면. undo는 끝난 뒤에 다시 읽은 기록이다.</summary>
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

        public static AfterModel ForFix(FixRun run, UndoLoad undo)
        {
            bool canUndo = undo.Entries.Count > 0;
            var items = run.Results.Select(r => new AfterItem(Copy.Subject(r.Id), Copy.OutcomeWord(r),
                Copy.OutcomeSentence(r, MayBeChanged(r.Id, undo)), r.Outcome == Outcome.Improved)).ToList();
            if (run.StillOffline)
                return new AfterModel(true, Copy.StillOfflineTitle, canUndo ? Copy.StillOfflineWithUndo : Copy.StillOfflineNoUndo, canUndo, items);

            int improved = run.Results.Count(r => r.Outcome == Outcome.Improved);
            int changed = run.Results.Count(r => r.Outcome == Outcome.NoChange || r.Outcome == Outcome.ChangedUnmeasured);
            bool advised = canUndo && run.Results.Any(r => r.Outcome == Outcome.NoChange || (r.Outcome == Outcome.Failed && MayBeChanged(r.Id, undo)));
            string title = Copy.AfterFixTitle(improved, changed, run.Results.Count);
            string? body = advised ? (improved > 0 ? Copy.UndoAdvisedMixed : Copy.UndoAdvised) : canUndo ? Copy.UndoPossible : null;
            return new AfterModel(true, title, body, advised, items);
        }

        /// <summary>확인되지 않은 기록이 남았거나 기록을 읽지 못하면, 실패했어도 그대로라고 말할 수 없다.</summary>
        static bool MayBeChanged(ProblemId id, UndoLoad undo) => undo.Unreadable || undo.Entries.Any(e => e.Id == id && !e.Confirmed);

        public static AfterModel ForUndo(FixRun run, UndoLoad undo)
        {
            bool canUndo = undo.Entries.Count > 0;
            var items = run.Results.Select(r => new AfterItem(Copy.Subject(r.Id), Copy.UndoWord(r.Outcome), Copy.UndoSentence(r.Outcome), IsUndone(r)))
                .Concat(run.Skipped.Select(s => new AfterItem(Copy.Subject(s.Id), Copy.UndoSkippedWord, Copy.SkippedSentence(s.Check), false))).ToList();
            int notUndone = items.Count(i => !i.IsGood), left = undo.Entries.Count - notUndone;
            string? body = undo.Unreadable ? Copy.UndoNotSure : left > 0 ? Copy.UndoLeft(left) : null;

            if (run.StillOffline)
                return new AfterModel(false, Copy.StillOfflineTitle, canUndo ? body : Copy.StillOfflineNoUndo, canUndo, items);
            string title = notUndone > 0 ? Copy.UndoIncomplete
                : undo.Unreadable || undo.Damaged || canUndo ? Copy.UndoFinished
                : items.Count == 0 ? Copy.NothingToUndo : Copy.AllUndone;
            return new AfterModel(false, title, body, left > 0, items);
        }

        static bool IsUndone(FixResult r) => r.Outcome == Outcome.ChangedUnmeasured;
    }
}
