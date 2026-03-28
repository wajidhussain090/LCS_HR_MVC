using System;
using MySql.Data.MySqlClient;

class Program
{
    static void Main()
    {
        string cs = "server=172.16.0.10;database=lcs_hr;uid=erpapp;pwd=ywr8zxzDbNj^K)y#_Ht3;port=3306;Allow User Variables=True;SslMode=Disabled;ConnectionReset=True;";
        using (var con = new MySqlConnection(cs))
        {
            con.Open();
            var cmd = new MySqlCommand("SELECT EMP_STATUS, COUNT(*) FROM hr_employeepersonaldetail GROUP BY EMP_STATUS;", con);
            using (var reader = cmd.ExecuteReader())
            {
                while (reader.Read())
                {
                    Console.WriteLine($"{reader[0]} - {reader[1]}");
                }
            }
        }
    }
}