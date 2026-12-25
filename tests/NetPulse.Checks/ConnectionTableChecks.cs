using System.Collections.ObjectModel;
using System.Collections.Specialized;
using NetPulse.Core;

internal static class ConnectionTableChecks
{
    internal static void Run(Action<bool, string> check)
    {
        var sockets = Enumerable.Range(1, 500)
            .Select(i => new ConnectionInfo((uint)i, "TCP", $"10.0.0.1:{10000 + i}", "192.0.2.1:443")
                { State = "Established" }).ToArray();
        var rows = new ObservableCollection<ConnectionInfo>(sockets);
        var actions = new List<NotifyCollectionChangedAction>();
        rows.CollectionChanged += (_, e) => actions.Add(e.Action);

        check(ConnectionDisplay.SameSnapshot(sockets, sockets.Reverse().ToArray()),
            "Перестановка снимка без изменений");
        check(ConnectionDisplay.SameSnapshot(sockets, sockets.Take(50).Reverse().Concat(sockets.Skip(50)).ToArray()),
            "Перестановка снимка при совпадающем хвосте");
        check(ConnectionDisplay.SameSnapshot(new[] { sockets[0], sockets[0], sockets[1] },
            new[] { sockets[1], sockets[0], sockets[0] }), "Снимок учитывает повторы при перестановке");
        check(!ConnectionDisplay.SameSnapshot(new[] { sockets[0], sockets[0], sockets[1] },
            new[] { sockets[0], sockets[1], sockets[1] }), "Снимок учитывает изменение количества повторов");

        var first = sockets[0] with { Pid = 0 };
        ConnectionInfo[] inserted = [first, .. sockets];
        check(ConnectionDisplay.TryReconcile(rows, inserted, ConnectionIdentity.From)
            && actions.SequenceEqual(new[] { NotifyCollectionChangedAction.Add })
            && rows.SequenceEqual(inserted) && ReferenceEquals(rows[1], sockets[0]),
            "Вставка в начало 500 строк без пересоздания хвоста");

        actions.Clear();
        check(ConnectionDisplay.TryReconcile(rows, sockets, ConnectionIdentity.From)
            && actions.SequenceEqual(new[] { NotifyCollectionChangedAction.Remove })
            && rows.SequenceEqual(sockets), "Удаление в начале 500 строк без Reset");

        actions.Clear();
        var changed = sockets.ToArray();
        changed[150] = changed[150] with { State = "CloseWait", Application = "Browser" };
        check(!ConnectionDisplay.SameSnapshot(sockets, changed)
            && ConnectionDisplay.TryReconcile(rows, changed, ConnectionIdentity.From)
            && actions.SequenceEqual(new[] { NotifyCollectionChangedAction.Replace })
            && rows.SequenceEqual(changed), "Изменение состояния сокета обновляет одну строку");

        actions.Clear();
        check(!ConnectionDisplay.TryReconcile(rows, changed.Reverse().ToArray(), ConnectionIdentity.From)
            && actions.Count == 0 && rows.SequenceEqual(changed), "Лимит изменений оставляет коллекцию нетронутой");

        var duplicate = sockets[0] with { Protocol = "UDP", State = "Bound" };
        var duplicateRows = new ObservableCollection<ConnectionInfo> { duplicate, duplicate, sockets[1] };
        ConnectionInfo[] duplicateTarget = [duplicate with { Application = "Other" }, sockets[1], sockets[1]];
        check(ConnectionDisplay.TryReconcile(duplicateRows, duplicateTarget, ConnectionIdentity.From)
            && duplicateRows.SequenceEqual(duplicateTarget), "Инкрементальный diff не теряет одинаковые сокеты");

        // Фиксированный seed: ключи могут повторяться с разными состояниями.
        // Успех всегда означает точное равенство; отказ никогда не правит список.
        var random = new Random(4302);
        ConnectionInfo[] Generate() => Enumerable.Range(0, random.Next(0, 20))
            .Select(_ => sockets[random.Next(0, 6)] with { State = random.Next(0, 2) == 0 ? "Listen" : "Established" })
            .ToArray();
        for (int i = 0; i < 300; i++)
        {
            var before = Generate();
            var target = Generate();
            var collection = new ObservableCollection<ConnectionInfo>(before);
            int notifications = 0;
            collection.CollectionChanged += (_, _) => notifications++;
            bool applied = ConnectionDisplay.TryReconcile(collection, target, ConnectionIdentity.From, maxChanges: 8);
            if (applied ? !collection.SequenceEqual(target) || notifications > 8 : !collection.SequenceEqual(before) || notifications != 0)
                throw new InvalidOperationException($"Некорректный diff таблицы соединений (случай {i})");
        }
        check(true, "300 детерминированных случаев diff с повторами и лимитом");
    }
}
