namespace Duxiva.ViewModels.CreateCommunity;

public enum CommunityType { Public, Restricted, Private }

public static class CommunityTypeText
{
    public static string Name(CommunityType t) => t switch
    {
        CommunityType.Public => "公共",
        CommunityType.Restricted => "受限",
        _ => "私人",
    };
}
