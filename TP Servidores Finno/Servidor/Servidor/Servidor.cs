using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

class Servidor
{
    const int PUERTO = 1234;
    const string PALABRA_ENVIO = "Cambio";
    const string PALABRA_FIN = "Fuera";

    // Usuarios conectados (usuario → socket), unicidad case-insensitive
    static readonly object candadoClientes = new object();
    static readonly Dictionary<string, Socket> Clientes = new Dictionary<string, Socket>(StringComparer.OrdinalIgnoreCase);

    static readonly object candadoConsola = new object();
    static void EscribirSeguro(string texto)
    {
        lock (candadoConsola) Console.WriteLine(texto);
    }

    // Detecta mensajes que terminan con línea "Cambio"
    static readonly Regex RegexMensaje = new Regex(@"(?ms)(.+?)\r?\nCambio\r?\n", RegexOptions.Compiled);

    // Validación de usuario: 1–25 caracteres permitidos (letras incl. tildes/Ñ, dígitos, _ . -)
    static readonly Regex RegexUsuario = new Regex(
        @"^[A-Za-zÁÉÍÓÚÜÑáéíóúüñ0-9_.-]{1,25}$",
        RegexOptions.Compiled
    );

    static void Main(string[] args)
    {
        IPAddress ip = IPAddress.Parse("127.0.0.1");
        var escuchador = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);

        try
        {
            escuchador.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            escuchador.Bind(new IPEndPoint(ip, PUERTO));
            escuchador.Listen(50);
            EscribirSeguro($"[SERVIDOR] Escuchando en {ip}:{PUERTO}");

            while (true)
            {
                var conexion = escuchador.Accept();
                EscribirSeguro($"[SERVIDOR] Conectado: {conexion.RemoteEndPoint}");
                _ = Task.Run(() => AtenderCliente(conexion));
            }
        }
        catch (Exception ex)
        {
            EscribirSeguro($"[SERVIDOR] Error en escuchador: {ex.Message}");
        }
    }

    static void AtenderCliente(Socket conexion)
    {
        string ep = SafeEndPoint(conexion);
        string? usuario = null;

        try
        {
            // —— Handshake de usuario: USER <nombre>\n ——
            while (true)
            {
                string? linea = LeerLinea(conexion);
                if (linea == null)
                {
                    EscribirSeguro($"[SERVIDOR] {ep} desconectado durante handshake.");
                    return;
                }

                if (linea.StartsWith("USER ", StringComparison.Ordinal))
                {
                    string candidato = linea.Substring(5).Trim();

                    // Validación
                    if (!RegexUsuario.IsMatch(candidato))
                    {
                        EnviarLinea(conexion, "INVALID"); // carácter raro o >25 o vacío
                        continue;
                    }

                    bool tomado;
                    lock (candadoClientes)
                    {
                        tomado = Clientes.ContainsKey(candidato);
                        if (!tomado) Clientes[candidato] = conexion;
                    }

                    if (tomado)
                    {
                        EnviarLinea(conexion, "TAKEN"); // nombre en uso
                        continue;
                    }

                    usuario = candidato;
                    EnviarLinea(conexion, "OK");
                    EscribirSeguro($"[SERVIDOR] Usuario '{usuario}' autenticado desde {ep}");
                    break; // handshake listo
                }
                else
                {
                    EnviarLinea(conexion, "EXPECT USER");
                }
            }

            // —— Bucle de mensajes (protocolo "radio") ——
            byte[] bufferBytes = new byte[4096];
            var acumulado = new StringBuilder();

            while (true)
            {
                int recibidos = conexion.Receive(bufferBytes);
                if (recibidos == 0) break; // cliente cerró

                string bloque = Encoding.UTF8.GetString(bufferBytes, 0, recibidos);
                acumulado.Append(bloque);

                // Procesar todos los mensajes completos que hayan llegado
                while (true)
                {
                    string texto = acumulado.ToString();
                    var m = RegexMensaje.Match(texto);
                    if (!m.Success) break;

                    string mensajeConSeparadores = m.Groups[1].Value; // incluye cabecera "---- {usuario} ----" y pie "-----------------"
                    EscribirSeguro(mensajeConSeparadores);

                    // Extraer cuerpo para evaluar si termina en "Fuera"
                    string cuerpo = ExtraerCuerpo(mensajeConSeparadores, out string? usuarioCabecera);
                    bool cerrar = cuerpo.TrimEnd().EndsWith(PALABRA_FIN, StringComparison.OrdinalIgnoreCase);

                    // ACK para el remitente
                    EnviarAck(conexion, "RECIBIDO\n");

                    // Difundir a los demás (reconstruimos el paquete completo con 'Cambio' al final)
                    string paqueteBroadcast = ReconstruirPaquete(mensajeConSeparadores);
                    Difundir(paqueteBroadcast, usuario!);

                    // Consumir lo ya procesado (mensaje + "Cambio\n")
                    int consumirHasta = m.Index + m.Length;
                    acumulado.Remove(0, consumirHasta);

                    if (cerrar)
                    {
                        EscribirSeguro($"[SERVIDOR] {ep} ({usuarioCabecera ?? usuario}) solicitó cerrar (Fuera).");
                        return; // finally cierra socket y libera usuario
                    }
                }
            }
        }
        catch (Exception ex)
        {
            EscribirSeguro($"[SERVIDOR] {ep} error: {ex.Message}");
        }
        finally
        {
            if (!string.IsNullOrEmpty(usuario))
            {
                lock (candadoClientes)
                {
                    if (Clientes.TryGetValue(usuario, out var s) && s == conexion)
                        Clientes.Remove(usuario);
                }
            }
            try { conexion.Shutdown(SocketShutdown.Both); } catch { }
            try { conexion.Close(); } catch { }
            EscribirSeguro($"[SERVIDOR] {ep} desconectado.");
        }
    }

    static string ReconstruirPaquete(string mensajeConSeparadores)
    {
        // Garantiza formato: (cabecera + cuerpo + pie) + "\nCambio\n"
        string p = mensajeConSeparadores;
        if (!p.EndsWith("\n")) p += "\n";
        p += PALABRA_ENVIO + "\n";
        return p;
    }

    static void Difundir(string paquete, string remitente)
    {
        List<(string user, Socket sock)> destinos;
        lock (candadoClientes)
        {
            destinos = new List<(string user, Socket sock)>(Clientes.Count);
            foreach (var kv in Clientes)
            {
                if (!kv.Key.Equals(remitente, StringComparison.OrdinalIgnoreCase))
                    destinos.Add((kv.Key, kv.Value));
            }
        }

        byte[] datos = Encoding.UTF8.GetBytes(paquete);

        foreach (var (user, sock) in destinos)
        {
            try
            {
                sock.Send(datos);
            }
            catch
            {
                // Si falla, cerramos y lo removemos del registro
                try { sock.Shutdown(SocketShutdown.Both); } catch { }
                try { sock.Close(); } catch { }
                lock (candadoClientes)
                {
                    if (Clientes.TryGetValue(user, out var s) && s == sock)
                        Clientes.Remove(user);
                }
                EscribirSeguro($"[SERVIDOR] Removido cliente '{user}' por error de envío.");
            }
        }
    }

    static void EnviarAck(Socket conexion, string texto)
    {
        try
        {
            byte[] bytes = Encoding.UTF8.GetBytes(texto);
            conexion.Send(bytes);
        }
        catch { /* si no se puede enviar, seguimos igual */ }
    }

    static void EnviarLinea(Socket s, string linea)
    {
        var datos = Encoding.UTF8.GetBytes(linea + "\n");
        s.Send(datos);
    }

    // Lee hasta '\n' (quita '\r' final si existe). Devuelve null si el cliente cierra.
    static string? LeerLinea(Socket s)
    {
        var bytes = new List<byte>(64);
        var buf = new byte[1];
        while (true)
        {
            int n = s.Receive(buf, 0, 1, SocketFlags.None);
            if (n == 0) return null; // cerró
            if (buf[0] == (byte)'\n') break;
            bytes.Add(buf[0]);
        }
        if (bytes.Count > 0 && bytes[bytes.Count - 1] == (byte)'\r') bytes.RemoveAt(bytes.Count - 1);
        return Encoding.UTF8.GetString(bytes.ToArray());
    }

    // Acepta cabecera "---- {usuario} ----"
    static string ExtraerCuerpo(string mensaje, out string? usuarioCabecera)
    {
        var m = Regex.Match(mensaje, @"(?s)^\s*---- (?<usuario>.+) ----\r?\n(?<cuerpo>.*)\r?\n-----------------\s*$");
        if (m.Success)
        {
            usuarioCabecera = m.Groups["usuario"].Value;
            return m.Groups["cuerpo"].Value;
        }
        usuarioCabecera = null;
        return mensaje;
    }

    static string SafeEndPoint(Socket s)
    {
        try { return s.RemoteEndPoint?.ToString() ?? "(desconocido)"; }
        catch { return "(desconocido)"; }
    }
}
