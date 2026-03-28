using System;
using MySql.Data.MySqlClient;

public class Test
{
    public static void Main()
    {
        foreach(var name in Enum.GetNames(typeof(MySqlSslMode))) {
            Console.WriteLine(name);
        }
    }
}