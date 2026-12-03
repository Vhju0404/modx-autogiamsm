using AutoGiamSM.ClientMod;
using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using UnityEngine;

public class Session_ME : ISession
{
	public class Sender
	{
		private readonly object sendLock = new object();

		public List<Message> sendingMessage;

		public Sender()
		{
			sendingMessage = new List<Message>();
		}

		public void AddMessage(Message message)
		{
			if (message == null)
			{
				return;
			}
			lock (sendLock)
			{
				sendingMessage.Add(message);
			}
		}

		public void Clear()
		{
			lock (sendLock)
			{
				sendingMessage.Clear();
			}
		}

		public void run(object state)
		{
			int myGen = (state is int) ? (int)state : _connGen;
			while (connected && myGen == _connGen)
			{
				try
				{
					if (getKeyComplete)
					{
						while (connected && myGen == _connGen)
						{
							Message m = null;
							lock (sendLock)
							{
								if (sendingMessage.Count == 0)
								{
									break;
								}
								m = sendingMessage[0];
								sendingMessage.RemoveAt(0);
							}
							if (m != null && myGen == _connGen)
							{
								doSendMessage(m, myGen);
							}
						}
					}
					try
					{
						Thread.Sleep(5);
					}
					catch (Exception ex)
					{
						Cout.LogError(ex.ToString());
					}
				}
				catch (Exception)
				{
					Res.outz("error send message! ");
				}
			}
		}
	}

	private class MessageCollector
	{
		private readonly int connGen;

		public MessageCollector(int gen)
		{
			connGen = gen;
		}

		public void run()
		{
			try
			{
				while (connected && connGen == _connGen)
				{
					Message message = readMessage();
					if (message == null)
					{
						if (connected && connGen == _connGen && string.IsNullOrEmpty(lastDisconnectReason))
							lastDisconnectReason = "EOF (readMessage returned null)";
						break;
					}
					try
					{
						if (message.command == -27)
						{
							getKey(message);
						}
						else
						{
							onRecieveMsg(message);
						}
					}
					catch (Exception)
					{
						Cout.println("LOI NHAN  MESS THU 1");
					}
					try
					{
						Thread.Sleep(5);
					}
					catch (Exception)
					{
						Cout.println("LOI NHAN  MESS THU 2");
					}
				}
			}
			catch (Exception ex3)
			{
				if (connected && connGen == _connGen && string.IsNullOrEmpty(lastDisconnectReason))
					lastDisconnectReason = ex3.GetType().Name + ": " + ex3.Message;
				Debug.Log("error read message!");
				Debug.Log(ex3.Message.ToString());
			}
			if (!connected || connGen != _connGen)
			{
				return;
			}
			bool wasConnectedLong = currentTimeMillis() - timeConnected > 500;
			if (connGen == _connGen)
			{
				cleanNetwork();
			}
			if (string.IsNullOrEmpty(lastDisconnectReason))
			{
				lastDisconnectReason = "Socket closed unexpectedly";
			}
			if (messageHandler != null)
			{
				if (wasConnectedLong)
				{
					messageHandler.onDisconnected(isMainSession);
				}
				else
				{
					messageHandler.onConnectionFail(isMainSession);
				}
			}
		}

		private void getKey(Message message)
		{
			try
			{
				sbyte b = message.reader().readSByte();
				key = new sbyte[b];
				for (int i = 0; i < b; i++)
				{
					key[i] = message.reader().readSByte();
				}
				for (int j = 0; j < key.Length - 1; j++)
				{
					key[j + 1] ^= key[j];
				}
				curR = 0;
				curW = 0;
				getKeyComplete = true;
				keyCompletedAt = mSystem.currentTimeMillis();
				GameMidlet.IP2 = message.reader().readUTF();
				GameMidlet.PORT2 = message.reader().readInt();
				GameMidlet.isConnect2 = ((message.reader().readByte() != 0) ? true : false);
				if (isMainSession && GameMidlet.isConnect2)
				{
					GameCanvas.connect2();
				}
			}
			catch (Exception ex)
			{
				Debug.Log("[MX] getKey ERR: " + ex.ToString());
			}
		}

		private static byte[] ReadExactBytes(BinaryReader reader, int count)
		{
			if (count < 0 || count > 8388608)
			{
				throw new IOException("Invalid NRO packet length: " + count);
			}
			byte[] buf = new byte[count];
			int offset = 0;
			while (offset < count)
			{
				int got = reader.Read(buf, offset, count - offset);
				if (got <= 0)
				{
					throw new EndOfStreamException("NRO stream closed mid-packet");
				}
				offset += got;
			}
			return buf;
		}

		private Message readMessage2(sbyte cmd)
		{
			int num = readKey(dis.ReadSByte()) + 128;
			int num2 = readKey(dis.ReadSByte()) + 128;
			int num3 = readKey(dis.ReadSByte()) + 128;
			int num4 = (num3 * 256 + num2) * 256 + num;
			sbyte[] array = new sbyte[num4];
			byte[] src = ReadExactBytes(dis, num4);
			Buffer.BlockCopy(src, 0, array, 0, num4);
			recvByteCount += 5 + num4;
			int num6 = recvByteCount + sendByteCount;
			strRecvByteCount = num6 / 1024 + "." + num6 % 1024 / 102 + "Kb";
			if (getKeyComplete)
			{
				for (int i = 0; i < array.Length; i++)
				{
					array[i] = readKey(array[i]);
				}
			}
			return new Message(cmd, array);
		}

		private Message readMessage()
		{
			try
			{
				sbyte b = dis.ReadSByte();
				if (getKeyComplete)
				{
					b = readKey(b);
				}
				if (b == -32 || b == -66 || b == 11 || b == -67 || b == -74 || b == -87 || b == 66)
				{
					return readMessage2(b);
				}
				int num;
				if (getKeyComplete)
				{
					sbyte b2 = dis.ReadSByte();
					sbyte b3 = dis.ReadSByte();
					num = ((readKey(b2) & 0xFF) << 8) | (readKey(b3) & 0xFF);
				}
				else
				{
					sbyte b4 = dis.ReadSByte();
					sbyte b5 = dis.ReadSByte();
					num = (b4 & 0xFF00) | (b5 & 0xFF);
				}
				sbyte[] array = new sbyte[num];
				byte[] src = ReadExactBytes(dis, num);
				Buffer.BlockCopy(src, 0, array, 0, num);
				recvByteCount += 5 + num;
				int num4 = recvByteCount + sendByteCount;
				strRecvByteCount = num4 / 1024 + "." + num4 % 1024 / 102 + "Kb";
				if (getKeyComplete)
				{
					for (int i = 0; i < array.Length; i++)
					{
						array[i] = readKey(array[i]);
					}
				}
				return new Message(b, array);
			}
			catch (Exception ex)
			{
				if (connected && connGen == _connGen)
					lastDisconnectReason = ex.GetType().Name + ": " + ex.Message;
				Debug.Log(ex.ToString());
			}
			return null;
		}
	}

	protected static Session_ME instance;

	private static NetworkStream dataStream;

	private static BinaryReader dis;

	private static BinaryWriter dos;

	public static IMessageHandler messageHandler;

	public static bool isMainSession;

	private static TcpClient sc;

	public static bool connected;

	public static bool connecting;

	private static Sender sender;

	public static Thread initThread;

	public static Thread collectorThread;

	public static Thread sendThread;

	public static int sendByteCount;

	public static int recvByteCount;

	private static volatile bool getKeyComplete;

	public static volatile bool clientTypeSent;
	public static long keyCompletedAt;
	public static volatile string lastDisconnectReason = "";

	private static int _connGen;

	public static sbyte[] key;

	private static sbyte curR;

	private static sbyte curW;

	private static int timeConnected;

	private long lastTimeConn;

	public static string strRecvByteCount;

	public static bool isCancel;

	private string host;

	private int port;

	public static int count;

	public static MyVector recieveMsg;

	private static readonly object recvLock = new object();

	private static readonly object sendStreamLock = new object();

	public Session_ME()
	{
		Debug.Log("init Session_ME");
	}

	public void clearSendingMessage()
	{
		sender.Clear();
	}

	public static Session_ME gI()
	{
		if (instance == null)
		{
			instance = new Session_ME();
		}
		return instance;
	}

	public bool isConnected()
	{
		return connected;
	}

	public bool IsReadyForLogin()
	{
		return connected && !connecting && getKeyComplete && clientTypeSent;
	}

	public void setHandler(IMessageHandler msgHandler)
	{
		messageHandler = msgHandler;
	}

	public void connect(string host, int port)
	{
		ModHooks.OnSessionConnecting(ref host, ref port);
		if (!connected && !connecting)
		{
			int myGen = Interlocked.Increment(ref _connGen);
			if (isMainSession)
			{
				ServerListScreen.testConnect = -1;
			}
			getKeyComplete = false;
			clientTypeSent = false;
			keyCompletedAt = 0;
			lastDisconnectReason = "";
			connecting = true;
			sc = null;
			this.host = host;
			this.port = port;
			Debug.Log("connecting...!");
			Debug.Log("host: " + host);
			Debug.Log("port: " + port);
			initThread = new Thread(NetworkInit);
			initThread.IsBackground = true;
			initThread.Start(myGen);
		}
	}

	private void NetworkInit(object state)
	{
		int myGen = (state is int) ? (int)state : _connGen;
		isCancel = false;
		connecting = true;
		Thread.CurrentThread.Priority = System.Threading.ThreadPriority.Highest;
		try
		{
			if (!doConnect(host, port, myGen))
			{
				return;
			}
			if (myGen == _connGen && messageHandler != null)
			{
				messageHandler.onConnectOK(isMainSession);
			}
		}
		catch (Exception ex)
		{
			if (myGen == _connGen)
			{
				lastDisconnectReason = "Connect: " + ex.GetType().Name + ": " + ex.Message;
				ModHooks.OnNetworkDiag("Session_ME: " + lastDisconnectReason);
				close();
				if (messageHandler != null)
				{
					messageHandler.onConnectionFail(isMainSession);
				}
			}
		}
	}

	public bool doConnect(string host, int port, int myGen)
	{
		TcpClient tcp = ModHooks.ConnectSocket(host, port);
		if (myGen != _connGen)
		{
			try { tcp.Close(); } catch { }
			return false;
		}
		try
		{
			lock (sendStreamLock)
			{
				if (myGen != _connGen)
				{
					try { tcp.Close(); } catch { }
					return false;
				}
				sc = tcp;
				dataStream = sc.GetStream();
				IPAddress ipAddress = ((IPEndPoint)sc.Client.RemoteEndPoint).Address;
				ModHooks.LastConnectedIp = ipAddress.ToString();
				dis = new BinaryReader(dataStream, new UTF8Encoding());
				dos = new BinaryWriter(dataStream, new UTF8Encoding());
				key = null;
				curR = 0;
				curW = 0;
				getKeyComplete = false;
				connected = true;
				timeConnected = currentTimeMillis();
			}
		}
		catch
		{
			try { tcp.Close(); } catch { }
			throw;
		}
		doSendMessage(new Message(-27), myGen);
		sendThread = new Thread(sender.run);
		sendThread.IsBackground = true;
		sendThread.Start(myGen);
		MessageCollector @object = new MessageCollector(myGen);
		Cout.LogError("new -----");
		collectorThread = new Thread(@object.run);
		collectorThread.IsBackground = true;
		collectorThread.Start();
		connecting = false;
		return true;
	}

	public void sendMessage(Message message)
	{
		count++;
		Res.outz("SEND MSG: " + message.command);
		sender.AddMessage(message);
	}

	private static void doSendMessage(Message m, int expectedGen)
	{
		if (m == null)
		{
			return;
		}
		lock (sendStreamLock)
		{
			if (expectedGen != _connGen || dos == null)
			{
				return;
			}
			try
			{
				sbyte[] data = m.getData();
				if (getKeyComplete)
				{
					sbyte value = writeKey(m.command);
					dos.Write(value);
				}
				else
				{
					dos.Write(m.command);
				}
				if (data != null)
				{
					int num = data.Length;
					if (getKeyComplete)
					{
						int num2 = writeKey((sbyte)(num >> 8));
						dos.Write((sbyte)num2);
						int num3 = writeKey((sbyte)(num & 0xFF));
						dos.Write((sbyte)num3);
					}
					else
					{
						dos.Write((ushort)num);
					}
					if (getKeyComplete)
					{
						for (int i = 0; i < data.Length; i++)
						{
							sbyte value2 = writeKey(data[i]);
							dos.Write(value2);
						}
					}
					else
					{
						for (int j = 0; j < data.Length; j++)
						{
							dos.Write(data[j]);
						}
					}
					sendByteCount += 5 + data.Length;
				}
				else
				{
					if (getKeyComplete)
					{
						int num4 = 0;
						int num5 = writeKey((sbyte)(num4 >> 8));
						dos.Write((sbyte)num5);
						int num6 = writeKey((sbyte)(num4 & 0xFF));
						dos.Write((sbyte)num6);
					}
					else
					{
						dos.Write((ushort)0);
					}
					sendByteCount += 5;
				}
				dos.Flush();
			}
			catch (Exception ex)
			{
				if (expectedGen == _connGen && connected && string.IsNullOrEmpty(lastDisconnectReason))
					lastDisconnectReason = "Send: " + ex.GetType().Name + ": " + ex.Message;
				Debug.Log(ex.StackTrace);
			}
		}
	}

	public static sbyte readKey(sbyte b)
	{
		sbyte[] array = key;
		if (array == null || array.Length == 0) return b;
		sbyte result = (sbyte)((array[curR++] & 0xFF) ^ (b & 0xFF));
		if (curR >= array.Length)
		{
			curR %= (sbyte)array.Length;
		}
		return result;
	}

	public static sbyte writeKey(sbyte b)
	{
		sbyte[] array = key;
		if (array == null || array.Length == 0) return b;
		sbyte result = (sbyte)((array[curW++] & 0xFF) ^ (b & 0xFF));
		if (curW >= array.Length)
		{
			curW %= (sbyte)array.Length;
		}
		return result;
	}

	public static void onRecieveMsg(Message msg)
	{
		if (msg == null)
		{
			return;
		}
		if (Thread.CurrentThread.Name == Main.mainThreadName)
		{
			if (messageHandler != null)
			{
				messageHandler.onMessage(msg);
			}
		}
		else
		{
			lock (recvLock)
			{
				recieveMsg.addElement(msg);
			}
		}
	}

	public static void update()
	{
		while (true)
		{
			if (Controller.isStopReadMessage)
			{
				break;
			}
			Message message = null;
			lock (recvLock)
			{
				if (recieveMsg.size() == 0)
				{
					break;
				}
				message = (Message)recieveMsg.elementAt(0);
				recieveMsg.removeElementAt(0);
			}
			if (message != null && messageHandler != null)
			{
				messageHandler.onMessage(message);
			}
		}
	}

	public void close()
	{
		cleanNetwork();
	}

	private static void cleanNetwork()
	{
		Interlocked.Increment(ref _connGen);
		getKeyComplete = false;
		clientTypeSent = false;
		keyCompletedAt = 0;
		try
		{
			connected = false;
			connecting = false;
			if (sender != null)
			{
				sender.Clear();
			}
			if (recieveMsg != null)
			{
				lock (recvLock)
				{
					recieveMsg.removeAllElements();
				}
			}
			if (sc != null)
			{
				try { sc.Close(); } catch { }
				sc = null;
			}
			lock (sendStreamLock)
			{
				key = null;
				curR = 0;
				curW = 0;
				if (dataStream != null)
				{
					try { dataStream.Close(); } catch { }
					dataStream = null;
				}
				if (dos != null)
				{
					try { dos.Close(); } catch { }
					dos = null;
				}
				if (dis != null)
				{
					try { dis.Close(); } catch { }
					dis = null;
				}
			}
			sendThread = null;
			collectorThread = null;
			if (isMainSession)
			{
				ServerListScreen.testConnect = 0;
			}
		}
		catch (Exception)
		{
		}
	}

	public static int currentTimeMillis()
	{
		return Environment.TickCount;
	}

	public static byte convertSbyteToByte(sbyte var)
	{
		if (var > 0)
		{
			return (byte)var;
		}
		return (byte)(var + 256);
	}

	public static byte[] convertSbyteToByte(sbyte[] var)
	{
		byte[] array = new byte[var.Length];
		for (int i = 0; i < var.Length; i++)
		{
			if (var[i] > 0)
			{
				array[i] = (byte)var[i];
			}
			else
			{
				array[i] = (byte)(var[i] + 256);
			}
		}
		return array;
	}

	static Session_ME()
	{
		instance = new Session_ME();
		isMainSession = true;
		sender = new Sender();
		key = null;
		strRecvByteCount = string.Empty;
		recieveMsg = new MyVector();
	}
}
