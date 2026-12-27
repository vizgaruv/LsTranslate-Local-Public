internal static class ReplayRules
{
    public static bool Accept(bool flex,int count,int needed,int unique) =>
        count>0 && count==unique && (flex || (count==94 && needed==88));
}
