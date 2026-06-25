namespace ParcialGrilla
{
    // Estructura para manejar las coordenadas (fila, columna)
    public record Posicion(int Fila, int Columna);

    // Enumerativo para identificar los movimientos
    public enum TipoMovimiento { Ninguno, Izquierda, Derecha, Arriba }
}