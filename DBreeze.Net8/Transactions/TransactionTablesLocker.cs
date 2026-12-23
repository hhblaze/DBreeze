/* 
  Copyright (C) 2012 dbreeze.tiesky.com / Alex Solovyov / Ivars Sudmalis.
  It's free software for those who think that it should be free.
*/

using System;
using System.Collections.Generic;
using DBreeze.Utils;
using DBreeze.SchemeInternal;

namespace DBreeze
{
    public enum eTransactionTablesLockTypes
    {
        EXCLUSIVE,
        SHARED
    }
    
    internal class TransactionTablesLocker
    {   
        Dictionary<int, internSession> _waitingSessions = new Dictionary<int, internSession>();
        Dictionary<int, internSession> _acceptedSessions = new Dictionary<int, internSession>();
        List<int> _waitingSessionSequence = new List<int>();

        DbReaderWriterLock _sync = new DbReaderWriterLock();

        object lock_disposed = new object();
        bool disposed = false;


        class internSession
        {
            public List<string> tableList;
            public eTransactionTablesLockTypes lockType= eTransactionTablesLockTypes.EXCLUSIVE;
            public DbThreadsGator gator = null;          
        }

        internal void AddSession(eTransactionTablesLockTypes lockType, string[] tables)
        {
            if (lockType != eTransactionTablesLockTypes.SHARED && lockType != eTransactionTablesLockTypes.EXCLUSIVE)
                throw new ArgumentOutOfRangeException(nameof(lockType));

            // Own and validate a single copy before publishing the session.
            // A waiting thread must retry with the very same patterns.
            var patterns = new List<string>(tables);
            for (int i = 0; i < patterns.Count; i++)
            {
                if (patterns[i] == null)
                    throw new ArgumentNullException(nameof(tables), "A table pattern cannot be null.");
                patterns[i] = DbUserTables.UserTablePatternIsOk(patterns[i]);
            }

            while (!TryAddSession(lockType, patterns))
            {
                // A wakeup is a request to check all conflicts again.
            }
        }

        private bool TryAddSession(eTransactionTablesLockTypes lockType, List<string> requestedTables)
        {
            lock (lock_disposed)
            {
                if (disposed)
                    return true;
            }

            internSession iSession = null;
            bool ret = true;
            int sessionId = Environment.CurrentManagedThreadId;

            _sync.EnterWriteLock();
            try
            {
                // A terminated writer can still own its session until Dispose.
                // Reject a second session before waiting on any other thread.
                if (_acceptedSessions.ContainsKey(sessionId))
                    throw DBreeze.Exceptions.DBreezeException.Throw(
                        DBreeze.Exceptions.DBreezeException.eDBreezeExceptions.TRANSACTION_NESTED_NOT_ALLOWED);

                foreach (var ses in _acceptedSessions)
                {
                    if ((ses.Value.lockType == eTransactionTablesLockTypes.EXCLUSIVE || lockType == eTransactionTablesLockTypes.EXCLUSIVE) &&
                        DbUserTables.TableNamesIntersect(ses.Value.tableList, requestedTables))
                    {
                        ret = false;
                        break;
                    }
                }

                // Respect every earlier conflicting waiter even when current accepted sessions
                // are compatible. Otherwise a stream of shared sessions can starve an exclusive one.
                foreach (var ses in _waitingSessionSequence)
                {
                    internSession xSes = null;
                    if (ses == sessionId)
                        break;
                    if (!_waitingSessions.TryGetValue(ses, out xSes))
                        continue;
                    if ((xSes.lockType == eTransactionTablesLockTypes.EXCLUSIVE || lockType == eTransactionTablesLockTypes.EXCLUSIVE) &&
                        DbUserTables.TableNamesIntersect(xSes.tableList, requestedTables))
                    {
                        ret = false;
                        break;
                    }
                }

                if (_waitingSessions.TryGetValue(sessionId, out iSession))
                {
                    //This session was in the waiting list once
                    if (ret)
                    {
                        //We have to take away session from waiting list
                        iSession.gator.Dispose();
                        iSession.gator = null;
                        _waitingSessions.Remove(sessionId);
                        _waitingSessionSequence.Remove(sessionId);
                    }
                    else
                    {
                        iSession.gator.CloseGate();
                    }
                }
                else
                {
                    //Creating new session
                    iSession = new internSession()
                    {
                        lockType = lockType,
                        tableList = requestedTables
                    };

                    if (!ret)
                    {
                        iSession.gator = new DbThreadsGator(false);
                        _waitingSessions.Add(sessionId, iSession);
                        _waitingSessionSequence.Add(sessionId);
                    }
                }

                if (ret)
                {
                    //Adding into accepted sessions                    
                    _acceptedSessions.Add(sessionId, iSession);
                }
            }
            finally
            {
                _sync.ExitWriteLock();
            }

            if (!ret)
            {
                //putting gate
                iSession.gator.PutGateHere();
            }

            return ret;

        }

        /// <summary>
        /// 
        /// </summary>
        public void RemoveSession()
        {
            RemoveSession(Environment.CurrentManagedThreadId);
        }

        /// <summary>
        /// Removes a session by its creating thread id.
        /// </summary>
        internal void RemoveSession(int sessionId)
        {
            lock (lock_disposed)
            {
                if (disposed)
                    return;
            }

            internSession iSession = null;
            List<int> ws = null;

            _sync.EnterWriteLock();
            try
            {
                if (!_acceptedSessions.TryGetValue(sessionId, out iSession))
                    return; //Should not happen

                if (iSession.gator != null)
                {
                    iSession.gator.Dispose();
                    iSession.gator = null;
                }

                _acceptedSessions.Remove(sessionId);

                ws = new List<int>(_waitingSessionSequence);
            }
            finally
            {
                _sync.ExitWriteLock();
            }


            if (ws != null && ws.Count > 0)
            {
                foreach (int wsId in ws)
                {

                    _sync.EnterReadLock();
                    try
                    {

                        if (!_waitingSessions.TryGetValue(wsId, out iSession))
                            continue;

                    }
                    finally
                    {
                        _sync.ExitReadLock();
                    }

                    try
                    {
                        if (iSession.gator != null)
                            iSession.gator.OpenGate();
                    }
                    catch
                    {
                    }

                }
            }


        }


        /// <summary>
        /// MUST BE CALLED BY ENGINE DISPOSE (After all other DBreeze disposes)
        /// </summary>
        public void Dispose()
        { 
            lock (lock_disposed)
            {
                if (disposed)
                    return;
                disposed = true;
            }

            _sync.EnterWriteLock();
            try
            {
                foreach (var ses in _waitingSessions)
                {
                    // Do not dispose a gate while another thread is inside Wait(). The waiter
                    // observes disposed=true on its next AddSession iteration and exits.
                    ses.Value.gator?.OpenGate();
                }

                _acceptedSessions.Clear();
                _waitingSessions.Clear();
                _waitingSessionSequence.Clear();
            }
            finally
            {
                _sync.ExitWriteLock();
            }

        }


    }
}
