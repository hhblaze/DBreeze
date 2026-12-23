/* 
  Copyright (C) 2012 dbreeze.tiesky.com / Alex Solovyov / Ivars Sudmalis.
  It's free software for those who think that it should be free.
*/

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Text;
using DBreeze.Utils;

namespace DBreeze.DataStructures
{
    /// <summary>
    /// Ierarchical DataStructure. Any node can have subnodes and own binary content
    /// </summary>
    public class DataAsTree
    {
        /// <summary>
        /// Node name
        /// </summary>
        public string NodeName = String.Empty;

        public long NodeId = 0;
        public long ParentNodeId = 0;

        /// <summary>
        /// This can be filled via constructor or extra when we insert a node
        /// </summary>
        public byte[] NodeContent = null;

        /// <summary>
        /// Internal. Holds reference to DataBlock representing Content. node.GetContent must be used to read out content.
        /// </summary>
        protected byte[] ContentRef = null;

        /// <summary>
        /// Real table name in DBreeze, that will hold the structure
        /// </summary>
        protected string DBreezeTableName = String.Empty;

        protected DBreeze.Transactions.Transaction Transaction = null;

        protected DBreeze.DataTypes.NestedTable nt2Read = null;
        protected DBreeze.DataTypes.NestedTable nt3Read = null;
        protected DBreeze.DataTypes.NestedTable nt2Write = null;    //Storing structure in format ParentId(long)+NodeId(long). Value depends upon type of file or folder
        protected DBreeze.DataTypes.NestedTable nt3Write = null;    //Storing node name for easy search

        protected DataAsTree RootNode = null;
        protected bool maximalInsertSpeed = false;


        /// <summary>
        /// Initializing Root Node
        /// </summary>
        /// <param name="DBreezeTableName">Real table name in DBreeze, that will hold the structure, must be synchronized with other tables in transaction</param>
        /// <param name="tran"></param>
        /// <param name="maximalInsertSpeed">will use DBreeze Technical_SetTable_OverwriteIsNotAllowed among transaction for DBreezeTableName</param>
        public DataAsTree(string DBreezeTableName, DBreeze.Transactions.Transaction tran, bool maximalInsertSpeed = false)
        {
            if (tran == null)
                throw new Exception("Transaction is null");

            if (RootNode != null)
                throw new Exception("Can't be more then one root node, use other constructor");

            //Setting up RootNode
            this.RootNode = this;

            this.Transaction = tran;
            this.maximalInsertSpeed = maximalInsertSpeed;
            this.DBreezeTableName = DBreezeTableName;
            this.NodeId = 0;
            this.ParentNodeId = 0;
        }

        /// <summary>
        /// Init nodes for insert under another node
        /// </summary>
        /// <param name="name"></param>
        /// <param name="content">optionaly can supply NodeContent</param>
        public DataAsTree(string name, byte[] content = null)
        {
            if (String.IsNullOrEmpty(name))
                throw new Exception("Node name can't be empty");

            if (Encoding.UTF8.GetByteCount(name) > 256)
                throw new Exception("Node name can't be more then 256");

            this.NodeContent = content;
            this.NodeName = name;

        }

        /// <summary>
        /// Internal
        /// </summary>
        protected DataAsTree()
        {

        }

        /// <summary>
        /// Internal
        /// </summary>
        /// <param name="node"></param>
        void CopyInternals(DataAsTree node)
        {
            node.RootNode = RootNode;
        }

        /// <summary>
        /// Internal
        /// </summary>
        void SetupReadTables()
        {
            var root = RootNode;
            if (root.nt2Read == null)
            {
                var structure = root.Transaction.SelectTable(root.DBreezeTableName, (byte)2, 0);
                var names = root.Transaction.SelectTable(root.DBreezeTableName, (byte)3, 0);
                structure.ValuesLazyLoadingIsOn = names.ValuesLazyLoadingIsOn = false;
                root.nt2Read = structure;
                root.nt3Read = names;
            }
        }

        /// <summary>
        /// Internal
        /// </summary>
        void SetupWriteTables()
        {
            var root = RootNode;
            if (root.nt2Write == null)
            {
                var structure = root.Transaction.InsertTable(root.DBreezeTableName, (byte)2, 0);
                var names = root.Transaction.InsertTable(root.DBreezeTableName, (byte)3, 0);
                structure.ValuesLazyLoadingIsOn = names.ValuesLazyLoadingIsOn = false;

                // A read before the first insert may have cached absent tables.
                root.nt2Read = root.nt2Write = structure;
                root.nt3Read = root.nt3Write = names;
            }

            if (root.maximalInsertSpeed)
            {
                root.nt2Write.Technical_SetTable_OverwriteIsNotAllowed();
                root.nt3Write.Technical_SetTable_OverwriteIsNotAllowed();
            }

        }

        /// <summary>
        /// Internal
        /// </summary>
        /// <param name="tran"></param>
        void CheckTransaction()
        {
            //if (tran == null)
            //    throw new Exception("Transaction is null");

            //if (tran.ManagedThreadId != Transaction.ManagedThreadId || tran.CreatedUdt != Transaction.CreatedUdt)
            //    throw new Exception("Wrong transaction is supplied");

            if (this.RootNode == null || this.RootNode.Transaction == null)
                throw new Exception("RootNode or Transaction is null");

            //if (tran.ManagedThreadId != Transaction.ManagedThreadId || tran.CreatedUdt != Transaction.CreatedUdt)
            //    throw new Exception("Wrong transaction is supplied");
        }

        /// <summary>
        /// Returns node by ParentIdAndNodeId
        /// </summary>
        /// <param name="parentNodeId"></param>
        /// <param name="nodeId"></param>
        /// <returns></returns>
        public DataAsTree GetNodeByParentIdAndNodeId(long parentNodeId, long nodeId)
        {
            CheckTransaction();
            SetupReadTables();

            var row = this.RootNode.nt2Read.Select<byte[], byte[]>(NodeKey(parentNodeId, nodeId));

            if (row.Exists)
                return SetupNodeFromRow(row);
            return null;
        }

        /// <summary>
        /// Returns nodes with suppled StartsWith name or complete name
        /// </summary>
        /// <param name="nameStartsWithPart"></param>
        /// <param name="tran"></param>
        /// <returns></returns>
        public IEnumerable<DataAsTree> GetNodesByName(string nameStartsWithPart)
        {
            CheckTransaction();
            SetupReadTables();

            byte[] val = null;
            byte[] prt = null;
            DBreeze.DataTypes.Row<byte[], byte[]> nodeRow = null;

            foreach (var row in this.RootNode.nt3Read.SelectForwardStartsWith<string, byte[]>(nameStartsWithPart))
            {
                val = row.Value;
                int i = 0;
                while ((prt = val.Substring(i, 16)) != null)
                {
                    nodeRow = this.RootNode.nt2Read.Select<byte[], byte[]>(prt);
                    if (nodeRow.Exists)
                        yield return SetupNodeFromRow(nodeRow);
                    i += 16;
                }
            }
        }



        /// <summary>
        /// Returns first level nodes by their parent. To go depper, for every returned node can be used ReadOutAllChildrenNodesFromCurrentRecursively
        /// </summary>
        /// <param name="parentId"></param>
        /// <returns></returns>
        public IEnumerable<DataAsTree> GetFirstLevelChildrenNodesByParentId(long parentId)
        {

            CheckTransaction();
            SetupReadTables();

            var fromKey = NodeKey(parentId, long.MinValue);
            var toKey = NodeKey(parentId, long.MaxValue);
            foreach (var row in RootNode.nt2Read.SelectForwardFromTo<byte[], byte[]>(fromKey, true, toKey, true))
                yield return SetupNodeFromRow(row);
        }

        // Two order-preserving Int64 components, identical to To_8_bytes_array_BigEndian.
        private static byte[] NodeKey(long parentId, long nodeId)
        {
            var key = new byte[16];
            BinaryPrimitives.WriteInt64BigEndian(key, parentId ^ long.MinValue);
            BinaryPrimitives.WriteInt64BigEndian(key.AsSpan(8), nodeId ^ long.MinValue);
            return key;
        }

        private const int NameOffset = 18;

        private static string ReadName(byte[] value)
        {
            // Version 1 accepts 256 UTF-8 bytes but stores the length in one byte.
            int length = value[17];
            if (length == 0 && value.Length == NameOffset + 256)
                length = 256;
            return Encoding.UTF8.GetString(value, NameOffset, length);
        }

        DataAsTree SetupNodeFromRow(DBreeze.DataTypes.Row<byte[], byte[]> row)
        {
            var value = row.Value;
            var node = new DataAsTree
            {
                ParentNodeId = BinaryPrimitives.ReadInt64BigEndian(row.Key) ^ long.MinValue,
                NodeId = BinaryPrimitives.ReadInt64BigEndian(row.Key.AsSpan(8)) ^ long.MinValue
            };
            if (value[0] == 1)
            {
                if (BinaryPrimitives.ReadUInt64BigEndian(value.AsSpan(1)) != 0)
                    node.ContentRef = value.AsSpan(1, 16).ToArray();
                node.NodeName = ReadName(value);
            }
            CopyInternals(node);
            return node;
        }

        /// <summary>
        /// Reading all children nodes
        /// </summary>
        /// <returns></returns>
        public IEnumerable<DataAsTree> GetChildren()
        {
            return GetFirstLevelChildrenNodesByParentId(NodeId);
        }

        /// <summary>
        /// Removes node
        /// </summary>
        /// <param name="parentNodeId"></param>
        /// <param name="nodeId"></param>
        public void RemoveNode(long parentNodeId, long nodeId)
        {
            CheckTransaction();
            SetupWriteTables();

            /*Removing from NameIndex*/
            byte[] key = NodeKey(parentNodeId, nodeId);
            var oldRow = RootNode.nt2Write.Select<byte[], byte[]>(key);
            if (oldRow.Exists)
                UpdateOldName(ReadName(oldRow.Value), key, null);

            RootNode.nt2Write.RemoveKey(key);
        }

        /// <summary>
        ///  Removes node
        /// </summary>
        /// <param name="node"></param>
        /// <param name="tran"></param>
        /// <param name="maximalSpeed"></param>
        public void RemoveNode(DataAsTree node)
        {
            this.RemoveNode(node.ParentNodeId, node.NodeId);
        }

        /// <summary>
        /// Adds or updates the nodes in one pass. Synchronize the tree table before writing.
        /// If enumeration or validation fails, completed nodes remain in the transaction.
        /// Roll back the transaction to discard the entire batch.
        /// </summary>
        public void AddNodes(IEnumerable<DataAsTree> nodes)
        {
            CheckTransaction();
            if (nodes == null)
                throw new Exception("Nodes are not supplied");

            using var items = nodes.GetEnumerator();
            if (!items.MoveNext())
                throw new Exception("Nodes are not supplied");

            // An iterator can write through another tree between yields. Publish
            // each completed ID before returning control to user code. Plain arrays
            // and List<T> have no such callbacks and need one counter write per batch.
            if (nodes is not DataAsTree[] && nodes.GetType() != typeof(List<DataAsTree>))
            {
                do { WriteSingle(items.Current); } while (items.MoveNext());
                return;
            }

            DataAsTree node = items.Current;
            int nameLength = ValidateNode(node);
            SetupWriteTables();
            long original = ReadCounter();
            long maxId = original;
            while (true)
            {
                maxId = WriteNode(node, nameLength, maxId);
                try
                {
                    if (!items.MoveNext())
                        break;
                    node = items.Current;
                    nameLength = ValidateNode(node);
                    if (node.NodeId == 0 && maxId == long.MaxValue)
                        throw new OverflowException("No automatic node identifiers remain.");
                }
                catch
                {
                    // The caller can catch an input error and still commit
                    // the valid prefix. Never attempt this after a storage failure.
                    if (maxId != original)
                        SaveCounter(maxId);
                    throw;
                }
            }
            SaveCounter(maxId);
        }

        /// <summary>
        /// Adds or updates a node. Synchronize the tree table before writing.
        /// </summary>
        public DataAsTree AddNode(DataAsTree node)
        {
            CheckTransaction();
            if (node == null)
                throw new Exception("Nodes is not supplied");

            WriteSingle(node);
            return node;
        }

        private void WriteSingle(DataAsTree node)
        {
            int nameLength = ValidateNode(node);
            SetupWriteTables();
            SaveCounter(WriteNode(node, nameLength, ReadCounter()));
        }

        private long ReadCounter() =>
            RootNode.Transaction.Select<byte, long>(RootNode.DBreezeTableName, 1).Value;

        private void SaveCounter(long id) =>
            RootNode.Transaction.Insert<byte, long>(RootNode.DBreezeTableName, 1, id);

        private static int ValidateNode(DataAsTree node)
        {
            if (node == null)
                throw new Exception("Node can't be empty");
            if (node.NodeId != 0 && node.NodeId == node.ParentNodeId)
                throw new Exception("node.NodeId can't be equal to node.ParentNodeId");
            if (string.IsNullOrEmpty(node.NodeName))
                throw new Exception("Node name can't be empty");
            int length = Encoding.UTF8.GetByteCount(node.NodeName);
            if (length > 256)
                throw new Exception("Node name can't be more then 256");
            return length;
        }

        private long WriteNode(DataAsTree node, int nameLength, long maxId)
        {
            var root = RootNode;
            bool automatic = node.NodeId == 0;
            long parent = automatic ? NodeId : node.ParentNodeId;
            long id = automatic ? checked(Math.Max(maxId, parent) + 1) : node.NodeId;
            byte[] key = NodeKey(parent, id);
            string name = node.NodeName.ToLower();
            string previousName = null;
            byte[] pointer = null;

            if (!automatic)
            {
                var old = root.nt2Write.Select<byte[], byte[]>(key);
                if (old.Exists)
                {
                    var bytes = old.Value;
                    previousName = ReadName(bytes);
                    // A previously returned node retains its 16-byte descriptor. Reuse
                    // the block only when that descriptor still describes the entire value.
                    if (node.NodeContent != null && node.ContentRef != null &&
                        bytes.AsSpan(1, 16).SequenceEqual(node.ContentRef) &&
                        BinaryPrimitives.ReadInt32BigEndian(node.ContentRef.AsSpan(12)) == node.NodeContent.Length)
                        pointer = node.ContentRef;
                }
            }

            // Protocol 1: version, block descriptor (or zeros), UTF-8 length, UTF-8 name.
            var value = new byte[NameOffset + nameLength];
            value[0] = 1;
            value[17] = unchecked((byte)nameLength);
            Encoding.UTF8.GetBytes(node.NodeName, value.AsSpan(NameOffset));
            if (node.NodeContent != null)
            {
                pointer = root.nt2Write.InsertDataBlock(pointer, node.NodeContent);
                pointer.CopyTo(value, 1);
            }

            // Old databases can have a counter behind an occupied key. Skip that
            // key without an extra lookup on the ordinary automatic-insert path.
            while (true)
            {
                root.nt2Write.Insert(key, value, out _, out bool occupied, automatic);
                if (!automatic || !occupied)
                    break;
                id = checked(id + 1);
                key = NodeKey(parent, id);
            }

            // A content-only edit keeps the existing index and the order of duplicates.
            bool indexed = previousName != null &&
                (previousName == node.NodeName || UpdateOldName(previousName, key, name));
            if (!indexed)
            {
                var index = root.nt3Write.Select<string, byte[]>(name);
                root.nt3Write.Insert(name, index.Exists ? index.Value.Concat(key) : key);
            }

            node.ParentNodeId = parent;
            node.NodeId = id;
            node.ContentRef = pointer;
            CopyInternals(node);
            return Math.Max(maxId, id);
        }

        private static bool ContainsKey(byte[] entries, byte[] key)
        {
            for (int i = 0; i < entries.Length; i += 16)
                if (entries.AsSpan(i, 16).SequenceEqual(key))
                    return true;
            return false;
        }

        // Returns true if the existing index entry already has the desired key.
        // Removal passes null. The stored format does not identify the writer's culture.
        private bool UpdateOldName(string oldName, byte[] key, string destination)
        {
            var names = RootNode.nt3Write;
            string name = oldName.ToLower();
            var row = names.Select<string, byte[]>(name);
            if (!row.Exists || !ContainsKey(row.Value, key))
            {
                // A different culture may have produced another key for this name.
                // Only search the index on a miss, and finish the scan before writing.
                row = null;
                foreach (var candidate in names.SelectForward<string, byte[]>())
                {
                    if (ContainsKey(candidate.Value, key))
                    {
                        row = candidate;
                        break;
                    }
                }
                if (row == null)
                    return false;
                name = row.Key;
            }
            if (name == destination)
                return true;

            var entries = row.Value;
            int kept = 0;
            for (int i = 0; i < entries.Length; i += 16)
            {
                if (entries.AsSpan(i, 16).SequenceEqual(key))
                    continue;
                if (kept != i)
                    entries.AsSpan(i, 16).CopyTo(entries.AsSpan(kept));
                kept += 16;
            }
            if (kept == 0)
                names.RemoveKey(name);
            else if (kept != entries.Length)
                names.Insert(name, entries.AsSpan(0, kept).ToArray());
            return false;
        }

        /// <summary>
        /// GetContent of a node, 
        /// </summary>
        /// <returns>null if content is absent</returns>
        public byte[] GetContent()
        {
            CheckTransaction();

            if (this.ContentRef == null)
                return null;

            this.SetupReadTables();

            return this.RootNode.nt2Read.SelectDataBlock(this.ContentRef);

        }

        /// <summary>
        /// Recursively reads out all children nodes starting from this recursiverly
        /// </summary>
        /// <returns></returns>
        public IEnumerable<DataAsTree> ReadOutAllChildrenNodesFromCurrentRecursively()
        {
            CheckTransaction();

            foreach (var node in ReadOutNodes(this))
                yield return node;
        }

        IEnumerable<DataAsTree> ReadOutNodes(DataAsTree node)
        {
            foreach (var tn in node.GetChildren())
            {
                yield return tn;
                foreach (var inode in ReadOutNodes(tn))
                    yield return inode;
            }
        }

        ///// <summary>
        ///// 
        ///// </summary>
        ///// <param name="tran"></param>
        //public void Test()
        //{
        //    this.SetupReadTables();

        //    byte[] val = null;
        //    DataAsTree node = null;

        //    foreach (var row in this.RootNode.nt2Read.SelectForward<byte[], byte[]>().Take(200))
        //    {
        //        val = row.Value;
        //        node = this.SetupNodeFromRow(row);

        //        Console.WriteLine("Parent: " + node.ParentNodeId + "; Node: " + node.NodeId + "; " + node.NodeName);
        //    }
        //}



    }
}
