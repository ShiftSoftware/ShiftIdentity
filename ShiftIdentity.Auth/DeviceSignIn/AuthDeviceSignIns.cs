using System.Data;
using Microsoft.EntityFrameworkCore;
using ShiftSoftware.ShiftIdentity.Auth.Data;

namespace ShiftSoftware.ShiftIdentity.Auth.DeviceSignIn;

/// <summary>
/// The rows of <see cref="AuthDeviceSignIn"/> on the host's context: what a flow over the package's table needs from it
/// (<see cref="Flows.AuthDeviceSignInFlow{TRow}"/>).
/// </summary>
public sealed class AuthDeviceSignIns
{
    private const string LockPrefix = "AuthDeviceSignIn:";

    private readonly DbContext db;
    private readonly string table;

    /// <param name="db">The host's context, whose model has the table.</param>
    /// <exception cref="InvalidOperationException">The model lacks the table.</exception>
    public AuthDeviceSignIns(DbContext db)
    {
        ArgumentNullException.ThrowIfNull(db);

        var entity = db.Model.FindEntityType(typeof(AuthDeviceSignIn))
            ?? throw new InvalidOperationException("The device sign-ins are not in the context's model: call ConfigureAuthDeviceSignIns.");

        this.db = db;
        table = entity.GetSchemaQualifiedTableName() ?? nameof(AuthDeviceSignIn);
    }

    /// <summary>Saves a new row, with whatever else is on the context. False when another row has its user code now.</summary>
    public async Task<bool> AddAsync(AuthDeviceSignIn row, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(row);

        db.Add(row);

        AuthDatabase.SetRowVersion(db, row, nameof(AuthDeviceSignIn.RowVersion));

        try
        {
            await db.SaveChangesAsync(cancellationToken);

            return true;
        }
        catch (DbUpdateException)
        {
            db.Entry(row).State = EntityState.Detached;

            if (await FindAsync(row.UserCodeDigest!, cancellationToken) is null)
                throw;

            return false;
        }
    }

    /// <summary>The row as it is now, not locked and not tracked; null when there is none.</summary>
    public Task<AuthDeviceSignIn?> ReadAsync(Guid id, CancellationToken cancellationToken)
    {
        return db.Set<AuthDeviceSignIn>()
            .AsNoTracking()
            .SingleOrDefaultAsync(x => x.ID == id, cancellationToken);
    }

    /// <summary>The row with this digest of a user code, not locked and not tracked; null when there is none.</summary>
    public Task<AuthDeviceSignIn?> FindAsync(byte[] userCodeDigest, CancellationToken cancellationToken)
    {
        return db.Set<AuthDeviceSignIn>()
            .AsNoTracking()
            .SingleOrDefaultAsync(x => x.UserCodeDigest == userCodeDigest, cancellationToken);
    }

    /// <summary>
    /// Locks the row until the open transaction ends, and returns it as it is now, tracked; null when there is none. On SQL
    /// Server a second caller waits. Elsewhere it does not, and the later of two saves fails with a
    /// <see cref="DbUpdateException"/>. Call <see cref="Changed"/> before the save.
    /// </summary>
    /// <exception cref="InvalidOperationException">No transaction is open.</exception>
    public async Task<AuthDeviceSignIn?> LockAsync(Guid id, CancellationToken cancellationToken)
    {
        if (db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("A device sign-in is locked inside the host's transaction.");

        await AuthDatabase.LockAsync(db, LockPrefix + table + ":" + id, cancellationToken);

        return await db.Set<AuthDeviceSignIn>().SingleOrDefaultAsync(x => x.ID == id, cancellationToken);
    }

    /// <summary>Says that a locked row was changed, before the host saves its context.</summary>
    public void Changed(AuthDeviceSignIn row)
    {
        ArgumentNullException.ThrowIfNull(row);

        // EF compares the values only when it looks for changes, and the row version follows them.
        db.ChangeTracker.DetectChanges();

        AuthDatabase.SetRowVersion(db, row, nameof(AuthDeviceSignIn.RowVersion));
    }

    /// <summary>
    /// Locks one row in a transaction of its own, calls <paramref name="change"/> with it, or with null when there is none, and
    /// saves it. Nothing the call tracks stays tracked.
    /// </summary>
    /// <exception cref="DbUpdateException">Another change came first, or the database could not be written.</exception>
    public async Task<TResult> ChangeAsync<TResult>(Guid id, Func<AuthDeviceSignIn?, TResult> change, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(change);

        var tracked = AuthDatabase.Tracked(db);

        try
        {
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);

            var row = await LockAsync(id, cancellationToken);
            var result = change(row);

            if (row is not null)
                Changed(row);

            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);

            return result;
        }
        finally
        {
            AuthDatabase.DetachNew(db, tracked);
        }
    }

    /// <summary>
    /// Deletes up to <paramref name="batchSize"/> rows whose time passed before <paramref name="cutoff"/>, oldest first, and
    /// returns how many it deleted. A host calls it from a job of its own; the session of a device does not need the row.
    /// </summary>
    public static async Task<int> DeleteExpiredAsync(DbContext db, DateTimeOffset cutoff, CancellationToken cancellationToken, int batchSize = 100)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(batchSize);

        var rows = db.Set<AuthDeviceSignIn>();

        var old = await rows
            .Where(x => x.ExpiresAt < cutoff)
            .OrderBy(x => x.ExpiresAt)
            .Select(x => x.ID)
            .Take(batchSize)
            .ToListAsync(cancellationToken);

        if (old.Count == 0)
            return 0;

        return await rows
            .Where(x => old.Contains(x.ID))
            .ExecuteDeleteAsync(cancellationToken);
    }
}
