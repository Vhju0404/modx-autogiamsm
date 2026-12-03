using System;
using System.IO;
using System.Threading;
using UnityEngine;

public class Rms
{
	public static int status;

	public static sbyte[] data;

	public static string filename;

	private const int INTERVAL = 5;

	private const int MAXTIME = 500;
    public static void saveRMS(string filename, sbyte[] data)
	{
		if (Thread.CurrentThread.Name == Main.mainThreadName)
		{
			__saveRMS(filename, data);
		}
		else
		{
			_saveRMS(filename, data);
		}
	}

	public static sbyte[] loadRMS(string filename)
	{
		if (Thread.CurrentThread.Name == Main.mainThreadName)
		{
			return __loadRMS(filename);
		}
		return _loadRMS(filename);
	}

	public static string loadRMSString(string fileName)
	{
		sbyte[] array = loadRMS(fileName);
		if (array == null)
		{
			return null;
		}
		DataInputStream dataInputStream = new DataInputStream(array);
		try
		{
			string result = dataInputStream.readUTF();
			dataInputStream.close();
			return result;
		}
		catch (Exception ex)
		{
			Cout.println(ex.StackTrace);
		}
		return null;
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

	public static void saveRMSString(string filename, string data)
	{
		DataOutputStream dataOutputStream = new DataOutputStream();
		try
		{
			dataOutputStream.writeUTF(data);
			saveRMS(filename, dataOutputStream.toByteArray());
			dataOutputStream.close();
		}
		catch (Exception ex)
		{
			Cout.println(ex.StackTrace);
		}
	}

	private static void _saveRMS(string filename, sbyte[] data)
	{
		if (status != 0)
		{
			Debug.LogError("Cannot save RMS " + filename + " because current is saving " + Rms.filename);
			return;
		}
		Rms.filename = filename;
		Rms.data = data;
		status = 2;
		int i;
		for (i = 0; i < 500; i++)
		{
			Thread.Sleep(5);
			if (status == 0)
			{
				break;
			}
		}
		if (i == 500)
		{
			Debug.LogError("TOO LONG TO SAVE RMS " + filename);
		}
	}

	private static sbyte[] _loadRMS(string filename)
	{
		if (status != 0)
		{
			Debug.LogError("Cannot load RMS " + filename + " because current is loading " + Rms.filename);
			return null;
		}
		Rms.filename = filename;
		data = null;
		status = 3;
		int i;
		for (i = 0; i < 500; i++)
		{
			Thread.Sleep(5);
			if (status == 0)
			{
				break;
			}
		}
		if (i == 500)
		{
			Debug.LogError("TOO LONG TO LOAD RMS " + filename);
		}
		return data;
	}

	public static void update()
	{
		if (status == 2)
		{
			status = 1;
			__saveRMS(filename, data);
			status = 0;
		}
		else if (status == 3)
		{
			status = 1;
			data = __loadRMS(filename);
			status = 0;
		}
	}

	public static int loadRMSInt(string file)
	{
		sbyte[] array = loadRMS(file);
		return (array != null) ? array[0] : (-1);
	}

	public static void saveRMSInt(string file, int x)
	{
		try
		{
			saveRMS(file, new sbyte[1] { (sbyte)x });
		}
		catch (Exception)
		{
		}
	}

	public static string GetiPhoneDocumentsPath()
	{
		return "Data//rms";
	}

	private static void __saveRMS(string filename, sbyte[] data)
	{
		if (string.IsNullOrEmpty(filename) || data == null) return;
		if (AutoGiamSM.ClientMod.ModHooks.IsManagedMode && AutoGiamSM.ClientMod.ModHooks.ShouldBlockRmsKey(filename, true)) return;
		try
		{
			string dir = GetiPhoneDocumentsPath();
			Directory.CreateDirectory(dir);
			string text = dir + "/" + filename;
			// Nếu file cache tài nguyên đã tồn tại đúng kích thước -> không ghi đè lại để tránh đụng độ I/O khi mở nhiều tab cùng lúc
			if (filename.Length > 2 && (filename.StartsWith("x1") || filename.StartsWith("x2") || filename.StartsWith("x3") || filename.StartsWith("x4") || filename.StartsWith("NRdata") || filename.StartsWith("NRskill") || filename.StartsWith("NRitem") || filename.StartsWith("NRmap") || filename.StartsWith("eff") || filename.StartsWith("img")))
			{
				FileInfo fi = new FileInfo(text);
				if (fi.Exists && fi.Length == data.Length)
				{
					return;
				}
			}
			byte[] raw = ArrayCast.cast(data);
			for (int attempt = 0; attempt < 3; attempt++)
			{
				try
				{
					using (FileStream fileStream = new FileStream(text, FileMode.Create, FileAccess.Write, FileShare.ReadWrite))
					{
						fileStream.Write(raw, 0, raw.Length);
						fileStream.Flush();
					}
					break;
				}
				catch (IOException)
				{
					if (attempt < 2) Thread.Sleep(15);
				}
			}
			Main.setBackupIcloud(text);
		}
		catch (Exception)
		{
		}
	}

	private static sbyte[] __loadRMS(string filename)
	{
		if (string.IsNullOrEmpty(filename)) return null;
		if (AutoGiamSM.ClientMod.ModHooks.IsManagedMode && AutoGiamSM.ClientMod.ModHooks.ShouldBlockRmsKey(filename, false)) return null;
		string path = GetiPhoneDocumentsPath() + "/" + filename;
		for (int attempt = 0; attempt < 3; attempt++)
		{
			try
			{
				if (!File.Exists(path)) return null;
				using (FileStream fileStream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
				{
					byte[] array = new byte[fileStream.Length];
					int offset = 0;
					while (offset < array.Length)
					{
						int read = fileStream.Read(array, offset, array.Length - offset);
						if (read <= 0) break;
						offset += read;
					}
					return ArrayCast.cast(array);
				}
			}
			catch (IOException)
			{
				if (attempt < 2) Thread.Sleep(15);
			}
			catch (Exception)
			{
				return null;
			}
		}
		return null;
	}

	public static void clearAll()
	{
		try
		{
			// Khi chạy auto đa tab dùng chung thư mục Data/rms, tuyệt đối không xóa sạch cache của các tab khác đang chạy
			if (AutoGiamSM.ClientMod.ModHooks.IsManagedMode)
			{
				return;
			}
			Cout.LogError3("clean rms");
			Directory.CreateDirectory(GetiPhoneDocumentsPath());
			FileInfo[] files = new DirectoryInfo(GetiPhoneDocumentsPath() + "/").GetFiles();
			foreach (FileInfo fileInfo in files)
			{
				try { fileInfo.Delete(); } catch { }
			}
		}
		catch (Exception)
		{
		}
	}

	public static void DeleteStorage(string path)
	{
		try
		{
			File.Delete(GetiPhoneDocumentsPath() + "/" + path);
		}
		catch (Exception)
		{
		}
	}

	public static string ByteArrayToString(byte[] ba)
	{
		string text = BitConverter.ToString(ba);
		return text.Replace("-", string.Empty);
	}

	public static byte[] StringToByteArray(string hex)
	{
		int length = hex.Length;
		byte[] array = new byte[length / 2];
		for (int i = 0; i < length; i += 2)
		{
			array[i / 2] = Convert.ToByte(hex.Substring(i, 2), 16);
		}
		return array;
	}

	public static void deleteRecord(string name)
	{
		try
		{
			PlayerPrefs.DeleteKey(name);
		}
		catch (Exception ex)
		{
			Cout.println("loi xoa RMS --------------------------" + ex.ToString());
		}
	}

	public static void clearRMS()
	{
		deleteRecord("data");
		deleteRecord("dataVersion");
		deleteRecord("map");
		deleteRecord("mapVersion");
		deleteRecord("skill");
		deleteRecord("killVersion");
		deleteRecord("item");
		deleteRecord("itemVersion");
	}

	public static void saveIP(string strID)
	{
		saveRMSString("NRIPlink", strID);
	}

	public static string loadIP()
	{
		string text = loadRMSString("NRIPlink");
		if (text == null)
		{
			return null;
		}
		return text;
	}
}
