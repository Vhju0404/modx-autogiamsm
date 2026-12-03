public class ItemOption
{
	public int param;

	public sbyte active;

	public sbyte activeCard;

	public ItemOptionTemplate optionTemplate;

	public ItemOption()
	{
	}

	public ItemOption(int optionTemplateId, int param)
	{
		if (optionTemplateId == 22)
		{
			optionTemplateId = 6;
			param *= 1000;
		}
		if (optionTemplateId == 23)
		{
			optionTemplateId = 7;
			param *= 1000;
		}
		this.param = param;
		ItemOptionTemplate[] arr = (GameScr.gI() != null) ? GameScr.gI().iOptionTemplates : null;
		if (arr != null && optionTemplateId >= 0 && optionTemplateId < arr.Length && arr[optionTemplateId] != null)
		{
			optionTemplate = arr[optionTemplateId];
		}
		else
		{
			optionTemplate = new ItemOptionTemplate
			{
				id = optionTemplateId,
				name = "Opt #" + optionTemplateId + " (+#)",
				type = -1
			};
		}
	}

	public string getOptionString()
	{
		return NinjaUtil.replace(optionTemplate.name, "#", param + string.Empty);
	}

	public string getOptionName()
	{
		return NinjaUtil.replace(optionTemplate.name, "+#", string.Empty);
	}

	public string getOptiongColor()
	{
		return NinjaUtil.replace(optionTemplate.name, "$", string.Empty);
	}
}
