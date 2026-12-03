public class ItemTemplates
{
	public static MyHashTable itemTemplates = new MyHashTable();

	public static void add(ItemTemplate it)
	{
		itemTemplates.put(it.id, it);
	}

	public static ItemTemplate get(short id)
	{
		ItemTemplate it = (ItemTemplate)itemTemplates.get(id);
		if (it != null)
		{
			return it;
		}
		return new ItemTemplate(id, 99, 3, "Item #" + id, string.Empty, 0, 0, 0, -1, false);
	}

	public static short getPart(short itemTemplateID)
	{
		return get(itemTemplateID).part;
	}

	public static short getIcon(short itemTemplateID)
	{
		return get(itemTemplateID).iconID;
	}
}
