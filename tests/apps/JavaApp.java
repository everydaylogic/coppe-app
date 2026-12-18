import javax.swing.*;
public class JavaApp {
    public static void main(String[] a) {
        SwingUtilities.invokeLater(() -> {
            JFrame f = new JFrame("coppe-java");
            JTextArea t = new JTextArea();
            f.add(new JScrollPane(t)); f.setBounds(80, 60, 600, 300);
            f.setDefaultCloseOperation(JFrame.EXIT_ON_CLOSE); f.setVisible(true); f.toFront(); t.requestFocus();
        });
    }
}
