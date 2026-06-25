using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Extensions.Configuration;
using Npgsql;

namespace ParcialDron
{
    public record Posicion(int X, int Y);

    class Program
    {
        private static readonly int[] EnFila = { -2, -2, 2, 2, -1, -1, 1, 1 };
        private static readonly int[] EnCol =  { -1, 1, -1, 1, -2, 2, -2, 2 };

        static void Main(string[] args)
        {
            Console.WriteLine("=== SIMULADOR DE TRAYECTORIA DE DRON ===");

            var builder = new ConfigurationBuilder()
                .SetBasePath(Directory.GetCurrentDirectory())
                .AddJsonFile("appsettings.json", optional: false, reloadOnChange: true);
            
            IConfiguration configuration = builder.Build();
            string connectionString = configuration.GetConnectionString("PostgresConnection")!;

            Console.Write("Ingrese la dimensión del terreno (N): ");
            if (!int.TryParse(Console.ReadLine(), out int n) || n < 1) return;

            Console.Write("Ingrese coordenada de despegue X (Fila): ");
            if (!int.TryParse(Console.ReadLine(), out int inicioX) || inicioX < 0 || inicioX >= n) return;

            Console.Write("Ingrese coordenada de despegue Y (Columna): ");
            if (!int.TryParse(Console.ReadLine(), out int inicioY) || inicioY < 0 || inicioY >= n) return;

            Posicion inicio = new Posicion(inicioX, inicioY);

            HashSet<Posicion> alcanzables = DeterminarAlcanzables(inicio, n);
            int totalAlcanzables = alcanzables.Count;

            int[,] tablero = new int[n, n];
            for (int i = 0; i < n; i++)
                for (int j = 0; j < n; j++)
                    tablero[i, j] = -1;

            tablero[inicio.X, inicio.Y] = 0;
            List<Posicion> secuenciaPasos = new List<Posicion> { inicio };

            bool exito = ResolverVuelo(inicio, 1, totalAlcanzables, tablero, secuenciaPasos, n);

            if (!exito)
            {
                Console.WriteLine("\n❌ SIN SOLUCIÓN: No existe una ruta que cubra las parcelas sin repetir.");
                return;
            }

            Console.WriteLine("\n=== MAPA DE RECORRIDO CALCULADO ===");
            int r = 0;
            while (r < n)
            {
                int c = 0;
                while (c < n)
                {
                    if (tablero[r, c] == -1) Console.Write(" . ".PadLeft(4));
                    else Console.Write(tablero[r, c].ToString().PadLeft(4));
                    c++;
                }
                Console.WriteLine();
                r++;
            }

            int masterId = 0;
            using (var conn = new NpgsqlConnection(connectionString))
            {
                conn.Open();
                using (var tx = conn.BeginTransaction())
                {
                    try
                    {
                        string sqlMaster = @"INSERT INTO tb_master_control (tamano_n, despegue_x, despegue_y) 
                                             VALUES (@n, @x, @y) RETURNING id;";
                        
                        using (var cmdMaster = new NpgsqlCommand(sqlMaster, conn, tx))
                        {
                            cmdMaster.Parameters.AddWithValue("n", n);
                            cmdMaster.Parameters.AddWithValue("x", inicio.X);
                            cmdMaster.Parameters.AddWithValue("y", inicio.Y);
                            masterId = Convert.ToInt32(cmdMaster.ExecuteScalar());
                        }

                        string sqlDetalle = @"INSERT INTO tb_det_log (master_id, etiqueta_paso, posicion_x, posicion_y) 
                                              VALUES (@masterId, @paso, @px, @py);";

                        int i = 0;
                        while (i < secuenciaPasos.Count)
                        {
                            Posicion pasoActual = secuenciaPasos[i];
                            int pasoReal = i;
                            int pasoOfuscado = (pasoReal % 2 == 0) ? pasoReal * 2 : pasoReal * -1;

                            using (var cmdDet = new NpgsqlCommand(sqlDetalle, conn, tx))
                            {
                                cmdDet.Parameters.AddWithValue("masterId", masterId);
                                cmdDet.Parameters.AddWithValue("paso", pasoOfuscado);
                                cmdDet.Parameters.AddWithValue("px", pasoActual.X);
                                cmdDet.Parameters.AddWithValue("py", pasoActual.Y);
                                cmdDet.ExecuteNonQuery();
                            }
                            i++;
                        }

                        tx.Commit();
                        Console.WriteLine($"\n💾 Simulación guardada con éxito. ID de Cabecera: {masterId}");
                    }
                    catch (Exception ex)
                    {
                        tx.Rollback();
                        Console.WriteLine($"❌ Error en la persistencia: {ex.Message}");
                        return;
                    }
                }

                Console.WriteLine("\n=== RECONSTRUCCIÓN DE LOS ÚLTIMOS 5 PASOS ===");
                string sqlReporte = @"SELECT etiqueta_paso, posicion_x, posicion_y 
                                      FROM tb_det_log 
                                      WHERE master_id = @masterId 
                                      ORDER BY id DESC LIMIT 5;";

                using (var cmdReporte = new NpgsqlCommand(sqlReporte, conn))
                {
                    cmdReporte.Parameters.AddWithValue("masterId", masterId);
                    using (var reader = cmdReporte.ExecuteReader())
                    {
                        while (reader.Read())
                        {
                            int pasoOfuscado = reader.GetInt32(0);
                            int posX = reader.GetInt32(1);
                            int posY = reader.GetInt32(2);
                            int pasoReal = (pasoOfuscado < 0) ? pasoOfuscado * -1 : pasoOfuscado / 2;

                            Console.WriteLine($"Coordenada: ({posX}, {posY}) -> Paso Real: {pasoReal} (Ofuscado: {pasoOfuscado})");
                        }
                    }
                }
            }
        }

        private static bool ResolverVuelo(Posicion actual, int conteoPasos, int objetivo, int[,] tablero, List<Posicion> secuencia, int n)
        {
            if (conteoPasos == objetivo) return true;
            List<Posicion> candidatos = ObtenerCandidatosOrdenados(actual, tablero, n);

            int k = 0;
            while (k < candidatos.Count)
            {
                Posicion candidato = candidatos[k];
                tablero[candidato.X, candidato.Y] = conteoPasos;
                secuencia.Add(candidato);

                if (ResolverVuelo(candidato, conteoPasos + 1, objetivo, tablero, secuencia, n)) return true;

                tablero[candidato.X, candidato.Y] = -1;
                secuencia.RemoveAt(secuencia.Count - 1);
                k++;
            }
            return false;
        }

        private static List<Posicion> ObtenerCandidatosOrdenados(Posicion p, int[,] tablero, int n)
        {
            var listaCandidatos = new List<KeyValuePair<Posicion, int>>();
            int i = 0;
            while (i < 8)
            {
                int nx = p.X + EnFila[i];
                int ny = p.Y + EnCol[i];
                if (nx >= 0 && nx < n && ny >= 0 && ny < n && tablero[nx, ny] == -1)
                {
                    Posicion candidato = new Posicion(nx, ny);
                    int grado = ContarSalidasLibres(candidato, tablero, n);
                    listaCandidatos.Add(new KeyValuePair<Posicion, int>(candidato, grado));
                }
                i++;
            }
            return listaCandidatos.OrderBy(x => x.Value).Select(x => x.Key).ToList();
        }

        private static int ContarSalidasLibres(Posicion p, int[,] tablero, int n)
        {
            int conteo = 0;
            int i = 0;
            while (i < 8)
            {
                int nx = p.X + EnFila[i];
                int ny = p.Y + EnCol[i];
                if (nx >= 0 && nx < n && ny >= 0 && ny < n && tablero[nx, ny] == -1) conteo++;
                i++;
            }
            return conteo;
        }

        private static HashSet<Posicion> DeterminarAlcanzables(Posicion inicio, int n)
        {
            var visitados = new HashSet<Posicion> { inicio };
            var cola = new Queue<Posicion>();
            cola.Enqueue(inicio);

            while (cola.Count > 0)
            {
                var actual = cola.Dequeue();
                int i = 0;
                while (i < 8)
                {
                    int nx = actual.X + EnFila[i];
                    int ny = actual.Y + EnCol[i];
                    if (nx >= 0 && nx < n && ny >= 0 && ny < n)
                    {
                        var vecino = new Posicion(nx, ny);
                        if (!visitados.Contains(vecino))
                        {
                            visitados.Add(vecino);
                            cola.Enqueue(vecino);
                        }
                    }
                    i++;
                }
            }
            return visitados;
        }
    }
}